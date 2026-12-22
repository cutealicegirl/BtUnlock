using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using BtUnlock.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;

namespace BtUnlock.Services;

public sealed class BluetoothMonitor : IDisposable
{
    private readonly AppConfig _cfg;
    private readonly Logger _log;
    private BluetoothLEAdvertisementWatcher? _bleWatcher;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<string, (int Rssi, DateTime Seen)> _bleSignals = new();
    private readonly ConcurrentDictionary<string, DiscoveredDevice> _devices = new();

    private PresenceState _state = PresenceState.Unknown;
    private DateTime _lastPresent = DateTime.MinValue;
    private DateTime _lastAutoLock = DateTime.MinValue;
    private DateTime _lastReconnect = DateTime.MinValue;
    /// <summary>最近一次 SDP 探测成功的设备（键：12 位纯十六进制 MAC），用于判定「已连接」。</summary>
    private readonly ConcurrentDictionary<string, DateTime> _pokeOk = new();
    private int _poking;
    private bool _lastHardLinked;
    private int _presentHits, _absentHits, _pollCount;
    private string _activeMac = "";
    private int _activeRssi = -127;
    private string _detail = "正在初始化蓝牙监控…";
    private bool _paused;

    public event Action<PresenceState, string>? PresenceChanged;
    public event Action? DevicesUpdated;
    public event Action? DetailChanged;

    public PresenceState State => _state;
    public bool Paused => _paused;
    public string Detail => _detail;
    public string ActiveMac => _activeMac;
    public int ActiveRssi => _activeRssi;
    public IReadOnlyCollection<DiscoveredDevice> Devices => _devices.Values.ToList();
    public bool IsWorkstationLocked => SessionLocker.IsSessionLockedOrUnavailable();

    public BluetoothMonitor(AppConfig cfg, Logger log)
    {
        _cfg = cfg;
        _log = log;
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        StartBleWatcher();
        _ = Task.Run(() => LoopAsync(_cts.Token));
        _log.Info("蓝牙监控已启动（双模：PAN 持久链路 + BLE/经典蓝牙信号兜底）");
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _log.Info(paused ? "监控已暂停" : "监控已恢复");
        SetDetail(paused ? "监控已暂停" : "监控运行中");
    }

    private void StartBleWatcher()
    {
        try
        {
            _bleWatcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Passive
            };
            _bleWatcher.Received += (_, e) =>
            {
                var mac = Win32Bluetooth.FormatMac(e.BluetoothAddress);
                _bleSignals[mac] = (e.RawSignalStrengthInDBm, DateTime.Now);
            };
            _bleWatcher.Start();
            _log.Info("BLE 被动广播监听已启动");
        }
        catch (Exception ex)
        {
            _log.Warn("BLE 广播监听不可用（不影响经典蓝牙/PAN 检测）：" + ex.Message);
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(ct);
            }
            catch (Exception ex)
            {
                _log.Error("监控轮询异常：" + ex.Message);
            }
            try { await Task.Delay(Math.Max(500, _cfg.PollIntervalMs), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task PollOnceAsync(CancellationToken ct)
    {
        _pollCount++;
        bool pairedChanged = false;

        // 1) 已配对设备 + fConnected
        List<DiscoveredDevice> paired;
        try { paired = Win32Bluetooth.GetPairedDevices(); }
        catch (Exception ex) { _log.Debug("枚举配对设备失败：" + ex.Message); paired = new(); }

        foreach (var d in paired)
        {
            var key = d.NormalizedMacKey();
            if (_devices.TryGetValue(key, out var old))
            {
                d.Rssi = old.Rssi;
                d.LastSeen = old.LastSeen;
                d.InquirySeen = old.InquirySeen;
            }
            // 配对列表只更新配对/连接属性，不刷新 LastSeen：
            // 已配对但离线的设备也会出现在列表里，误刷新会导致永远判定「在场」
            _devices[key] = d;
            pairedChanged = true;
        }

        // 2) 经典蓝牙查询（每 4 轮一次，发现附近可被发现的设备）
        if (_pollCount % 4 == 1)
        {
            try
            {
                var nearby = await Task.Run(() => Win32Bluetooth.InquiryNearby(2), ct);
                foreach (var d in nearby)
                {
                    var key = d.NormalizedMacKey();
                    if (_devices.TryGetValue(key, out var old))
                    {
                        d.Rssi = old.Rssi;
                        d.Paired |= old.Paired;
                        // 连接状态不继承旧值：必须以本次查询或 BluetoothGetDeviceInfo 的实时结果为准
                        if (string.IsNullOrEmpty(d.Name)) d.Name = old.Name;
                    }
                    d.InquirySeen = DateTime.Now;
                    d.LastSeen = DateTime.Now;
                    _devices[key] = d;
                    pairedChanged = true;
                }
            }
            catch (Exception ex) { _log.Debug("蓝牙查询失败：" + ex.Message); }
        }

        // 3) BLE 广播信号合并（未出现过的新地址也直接入表，不依赖旧的 LastSeen）
        foreach (var (mac, sig) in _bleSignals)
        {
            if ((DateTime.Now - sig.Seen).TotalSeconds > 10) continue;
            var key = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
            if (key.Length != 12) continue;
            if (_devices.TryGetValue(key, out var d))
            {
                d.Rssi = sig.Rssi;
                d.LastSeen = sig.Seen;
                if (string.IsNullOrEmpty(d.Source) || d.Source == "蓝牙查询") d.Source = "BLE 广播";
            }
            else
            {
                _devices[key] = new DiscoveredDevice
                {
                    Mac = DeviceKeyExt.AuthMacFormat(key),
                    BluetoothAddress = Win32Bluetooth.ParseMac(key),
                    Name = DeviceKeyExt.AuthMacFormat(key),
                    Rssi = sig.Rssi,
                    LastSeen = sig.Seen,
                    Source = "BLE 广播"
                };
                pairedChanged = true;
            }
        }

        // 4) PAN 适配器状态
        bool panUp = IsPanAdapterUp();

        // 5) 评估授权设备在场状态
        var auth = _cfg.AuthorizedDevices.ToList();
        AuthorizedDevice? best = null;
        bool seen = false;
        bool linked = false;
        bool configDirty = false;
        int bestRssi = -127;

        foreach (var dev in auth)
        {
            if (!AuthorizedDevice.TryNormalize(dev.Mac, out var norm)) continue;
            // _devices 的键是 12 位纯十六进制（无冒号），而 TryNormalize 返回带冒号格式
            var key = new string(norm.Where(char.IsAsciiHexDigit).ToArray());
            _devices.TryGetValue(key, out var info);
            var rssi = info?.Rssi ?? -127;

            // 实时同步配对状态（授权时可能尚未配对，之后在系统蓝牙里配对成功）
            if (info != null && dev.IsPaired != info.Paired)
            {
                dev.IsPaired = info.Paired;
                configDirty = true;
            }

            // 对已配对设备实时刷新 fConnected（PAN 链路建立后该标志为 true）
            // 严格以实时查询为准，避免旧 Connected=true 残留导致永不锁屏
            bool connected = info?.Connected == true;
            if (info != null && (dev.IsPaired || info.Paired))
            {
                var fresh = Win32Bluetooth.RefreshDevice(info.BluetoothAddress);
                if (fresh != null)
                    connected = fresh.Value.Connected;
            }

            // 必须确认该设备本身处于连接状态，不能仅凭「已配对 + PAN 网卡存在」判为在场
            bool inRangeViaPan = panUp && connected;
            bool seenViaInquiry = info != null && (DateTime.Now - info.InquirySeen).TotalSeconds <= 5;
            bool seenViaBle = rssi > -127 && (DateTime.Now - (info?.LastSeen ?? DateTime.MinValue)).TotalSeconds <= 8;
            // 手机重开蓝牙后 Windows 不会自动重连 PAN；看门狗用 SDP 探测重新拉起 ACL 链路，
            // 探测成功后 30 秒内视为在附近且已连接
            bool pokeFresh = _pokeOk.TryGetValue(key, out var pokeAt) &&
                             (DateTime.Now - pokeAt).TotalSeconds <= 30;

            // 严格模式：认「已配对且实际建立链路」，或「白名单地址本人发出的新鲜广播」
            // （手机蓝牙重开时 Windows 不会自动重连 PAN，但手机蓝牙开着就会持续发 BLE 广播）
            bool bleFresh = seenViaBle && rssi >= _cfg.UnlockRssiThreshold;
            bool thresholdOk = _cfg.StrictPairedOnly
                ? (((connected || inRangeViaPan || pokeFresh) && (info?.Paired == true || dev.IsPaired)) || bleFresh)
                : connected || inRangeViaPan || bleFresh ||
                  (seenViaInquiry && !seenViaBle);

            // 只有真正在场（链路连接 / 新鲜信号 / 查询命中）才更新授权设备显示信号；
            // 否则应显示 -127，避免信号已丢失却仍停留在旧 dBm 值误导诊断
            if (thresholdOk)
            {
                dev.LastRssi = rssi;
                dev.LastSeen = DateTime.Now;
            }
            else
            {
                dev.LastRssi = -127;
            }
            if (connected || inRangeViaPan) linked = true;
            if (thresholdOk)
            {
                seen = true;
                if (best == null || rssi > bestRssi)
                {
                    best = dev;
                    bestRssi = rssi;
                }
            }
        }

        if (configDirty)
        {
            try { _cfg.Save(); } catch (Exception ex) { _log.Debug("保存配对状态失败：" + ex.Message); }
        }
        if (pairedChanged) DevicesUpdated?.Invoke();
        _lastHardLinked = linked;

        // 6) 滞后状态机（避免阈值附近反复锁/解锁）
        bool enabled = _cfg.Enabled && !_paused;
        if (enabled && seen)
        {
            _presentHits++;
            _absentHits = 0;
            _lastPresent = DateTime.Now;
        }
        else
        {
            _absentHits++;
            _presentHits = 0;
        }

        var newState = _state;
        if (enabled && _state != PresenceState.Present && _presentHits >= Math.Max(1, _cfg.PresentConfirmCount))
            newState = PresenceState.Present;
        else if (_state == PresenceState.Present && (
                     (_absentHits >= Math.Max(1, _cfg.AbsentConfirmCount) &&
                      (DateTime.Now - _lastPresent).TotalSeconds >= _cfg.LockGraceSec) ||
                     (DateTime.Now - _lastPresent).TotalSeconds >= _cfg.SignalLossTimeoutSec))
            newState = PresenceState.Absent;
        else if (enabled && _state == PresenceState.Unknown)
            newState = PresenceState.Absent; // 已启用但尚未检测到设备，应显示「不在附近」而非「已停用」
        else if (!enabled)
            newState = PresenceState.Unknown;

        if (newState != _state)
        {
            var prev = _state;
            _state = newState;
            var msg = newState switch
            {
                PresenceState.Present => $"授权设备靠近/已连接：{best?.Name ?? "已授权手机"}（{best?.Mac ?? ""}，{(linked ? "PAN/链路" : "蓝牙信号 " + bestRssi + " dBm")}）",
                PresenceState.Absent => _cfg.AuthorizedDevices.Count == 0
                    ? "尚未授权任何设备，等待在界面中添加白名单"
                    : "授权设备已离开或蓝牙断开",
                _ => "监控已停用"
            };
            _log.Info(msg);
            PresenceChanged?.Invoke(_state, msg);

            if (newState == PresenceState.Absent && prev == PresenceState.Present &&
                _cfg.AuthorizedDevices.Count > 0 && _cfg.AutoLock && !_paused &&
                (DateTime.Now - _lastAutoLock).TotalSeconds >= _cfg.AutoLockCooldownSec &&
                !IsWorkstationLocked)
            {
                _lastAutoLock = DateTime.Now;
                _log.Info(SessionLocker.IsInteractiveUserSession()
                    ? "触发自动锁屏 LockWorkStation()"
                    : "触发自动锁屏（后台代理跨会话投递）");
                SessionLocker.LockWorkstation(_log);
            }
        }

        _activeMac = best?.Mac ?? "";
        _activeRssi = bestRssi;
        var detail = _state switch
        {
            PresenceState.Present => linked
                ? $"已连接 · {best?.Name}（PAN 持久链路）"
                : $"已靠近 · {best?.Name}（{bestRssi} dBm）",
            PresenceState.Absent => _cfg.AuthorizedDevices.Count == 0
                ? "未授权任何设备，解锁功能未启用"
                : _cfg.StrictPairedOnly
                    ? "未检测到已授权设备的连接或广播（严格模式）"
                    : "授权设备不在附近",
            _ => _paused ? "监控已暂停" : "监控已停用"
        };
        SetDetail(detail);

        // 7) 写入供凭据提供程序读取的实时在场凭据
        PresenceStore.Write(new PresenceSnapshot
        {
            Mac = _state == PresenceState.Present ? _activeMac : "",
            Name = best?.Name ?? "",
            State = _state.ToString(),
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            AutoSubmit = _cfg.AutoSubmitCredential && _cfg.AutoUnlock,
            Enabled = _cfg.Enabled && _cfg.AutoUnlock
        });

        // 8) 自动重连看门狗：手机重开蓝牙后 Windows 不会自动重连 PAN，
        //    这里用 RFCOMM/SDP 探测（BluetoothDevice.GetRfcommServicesAsync）把 ACL 链路重新拉起；
        //    BluetoothSetServiceState / BluetoothAuthenticateDeviceEx 都无法真正发起连接
        bool needPoke = _state != PresenceState.Present || !_lastHardLinked;
        if (_cfg.PanWatchdog && _cfg.Enabled && !_paused && needPoke &&
            (DateTime.Now - _lastReconnect).TotalSeconds >= Math.Max(5, _cfg.ReconnectIntervalSec))
        {
            _lastReconnect = DateTime.Now;
            foreach (var dev in auth)
            {
                if (!AuthorizedDevice.TryNormalize(dev.Mac, out var norm)) continue;
                var key = new string(norm.Where(char.IsAsciiHexDigit).ToArray());
                _devices.TryGetValue(key, out var info);
                if (info == null || (!dev.IsPaired && !info.Paired)) continue;
                _ = PokeDeviceAsync(info.BluetoothAddress, key, string.IsNullOrWhiteSpace(dev.Name) ? dev.Mac : dev.Name);
            }
        }
    }

    /// <summary>对已配对手机做一次 RFCOMM 服务查询，强制建立蓝牙 ACL 链路（成功即视为在附近）。</summary>
    private async Task PokeDeviceAsync(ulong address, string key, string name)
    {
        if (Interlocked.CompareExchange(ref _poking, 1, 0) != 0) return;
        try
        {
            var bt = await BluetoothDevice.FromBluetoothAddressAsync(address);
            if (bt == null)
            {
                _log.Debug($"蓝牙探测重连 [{name}]：系统中未找到该设备");
                return;
            }
            var task = bt.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask();
            var done = await Task.WhenAny(task, Task.Delay(4000));
            if (done != task)
            {
                _log.Debug($"蓝牙探测重连 [{name}]：探测超时（手机蓝牙可能未开或不在附近）");
                return;
            }
            var res = await task;
            bool live = res.Services.Count > 0 || bt.ConnectionStatus == BluetoothConnectionStatus.Connected;
            if (live)
            {
                _pokeOk[key] = DateTime.Now;
                _log.Debug($"蓝牙探测重连 [{name}]：成功，蓝牙链路已建立（发现 {res.Services.Count} 个服务）");
            }
            else
            {
                _log.Debug($"蓝牙探测重连 [{name}]：手机无响应（蓝牙未开或不在附近）");
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"蓝牙探测重连 [{name}] 异常：{ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _poking, 0);
        }
    }

    private static bool IsPanAdapterUp()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                bool isBt = nic.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ||
                            nic.Name.Contains("蓝牙", StringComparison.OrdinalIgnoreCase) ||
                            nic.Name.Contains("PAN", StringComparison.OrdinalIgnoreCase);
                if (!isBt) continue;
                var ip = nic.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                if (ip != null && !ip.Address.ToString().StartsWith("169.254."))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private void SetDetail(string detail)
    {
        if (_detail == detail) return;
        _detail = detail;
        DetailChanged?.Invoke();
    }

    public static void LockWorkStation() => user32_LockWorkStation();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool user32_LockWorkStation();

    public void Dispose()
    {
        _cts?.Cancel();
        try { _bleWatcher?.Stop(); } catch { }
        _bleWatcher = null;
    }
}

internal static class DeviceKeyExt
{
    public static string NormalizedMacKey(this DiscoveredDevice d) =>
        new string(d.Mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();

    public static string AuthMacFormat(string normalizedHex)
    {
        var s = new string(normalizedHex.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        return s.Length == 12 ? string.Join(":", Enumerable.Range(0, 6).Select(i => s.Substring(i * 2, 2))) : normalizedHex;
    }
}
