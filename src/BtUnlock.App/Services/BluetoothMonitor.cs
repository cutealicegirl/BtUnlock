using System.Collections.Concurrent;
using System.Runtime.InteropServices;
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
    /// <summary>各授权设备最近一次确认蓝牙链路真正连通的时间，容忍 Win32 偶发瞬态 false。</summary>
    private readonly ConcurrentDictionary<string, DateTime> _lastConnectedAt = new();
    /// <summary>最近一次收到授权手机的任何有效信号（用于弱信号兜底）。</summary>
    private DateTime _lastAnySignalAt = DateTime.MinValue;
    /// <summary>最近一次 SDP 探测成功的设备（键：12 位纯十六进制 MAC），用于判定「已连接」。</summary>
    private readonly ConcurrentDictionary<string, DateTime> _pokeOk = new();
    private int _poking;
    private int _forcePoll;
    private bool _lastHardLinked;
    private int _presentHits, _absentHits, _pollCount;
    private string _activeMac = "";
    private int _activeRssi = -127;
    private string _detail = "正在检测手机…";
    private bool _paused;
    /// <summary>本轮开始检测的时间：启动 / 进入锁屏 / 设备离开 / 手动重扫 / 恢复检测。</summary>
    private DateTime _detectionStart = DateTime.Now;
    /// <summary>本轮首次检测到授权设备一手信号的时间；用于拆分「检测设备」与「识别置可解锁」两段用时。</summary>
    private DateTime _deviceFirstSeenAt = DateTime.MinValue;
    private int _cleanupTick;
    private DateTime _lastSessionCheck = DateTime.MinValue;
    private bool _sessionLocked;
    private DateTime _pendingLockAt = DateTime.MinValue;
    private DateTime _bleFastAt = DateTime.MinValue;
    private DateTime _lastSampleAt = DateTime.MinValue;
    private bool _radioAvailable = true;
    /// <summary>信号暂时丢失、正在做「判离线前」限时主动重连确认。</summary>
    private volatile bool _reconnecting;
    /// <summary>本轮重连确认中已连续失败的次数；任一成功即归零。</summary>
    private volatile int _reconnectAttempts;
    /// <summary>本轮重连确认的起点，用于限时兜底，防止探测无法启动时无限拖住自动锁屏。</summary>
    private DateTime _reconnectStartedAt = DateTime.MinValue;

    public event Action<PresenceState, string>? PresenceChanged;
    public event Action? DevicesUpdated;
    public event Action? DetailChanged;
    /// <summary>产生新的识别耗时样本（检测设备 + 识别置为可解锁）时触发，供界面立即刷新备注。</summary>
    public event Action? StatsChanged;

    public PresenceState State => _state;
    public bool Paused => _paused;
    /// <summary>本机蓝牙无线电是否可用；关闭蓝牙 / 飞行模式时为 false，此时不采信任何缓存信号。</summary>
    public bool RadioAvailable => _radioAvailable;
    /// <summary>是否处于判离线前的重连确认阶段（供主界面与锁屏界面显示真实状态）。</summary>
    public bool Reconnecting => _reconnecting;
    /// <summary>重连确认阶段已失败次数，供界面显示进度。</summary>
    public int ReconnectAttempts => _reconnectAttempts;
    public int ReconnectRetryCount => Math.Max(1, _cfg.ReconnectRetryCount);
    /// <summary>最近一次射频层一手信号的 Unix 秒；无一手信号时为 0（锁屏组件据此拒绝解锁）。</summary>
    private long SignalAtUnix => _lastAnySignalAt == DateTime.MinValue
        ? 0 : new DateTimeOffset(_lastAnySignalAt).ToUnixTimeSeconds();
    public string Detail => _detail;
    public string ActiveMac => _activeMac;
    public int ActiveRssi => _activeRssi;
    public ICollection<DiscoveredDevice> Devices => _devices.Values;
    public double LastDetectionSeconds => _cfg.LastDetectionSeconds;
    public double AverageDetectionSeconds => _cfg.DetectionDurations.Count > 0
        ? _cfg.DetectionDurations.Average() : -1;
    public int DetectionCount => _cfg.DetectionDurations.Count;
    /// <summary>本轮识别已用时（从开始检测到当前），用于界面实时备注。</summary>
    public double CurrentDetectionSeconds => Math.Max(0, (DateTime.Now - _detectionStart).TotalSeconds);

    /// <summary>重新开始本轮检测计时（手动扫描或恢复检测时调用）。</summary>
    public void ResetDetectionClock()
    {
        _detectionStart = DateTime.Now;
        _deviceFirstSeenAt = DateTime.MinValue;
        _presentHits = 0;
    }

    /// <summary>仅在本轮尚未开始计时时记录首次检测到授权设备一手信号的时刻。</summary>
    private void MarkDeviceFirstSeen(DateTime at)
    {
        if (_deviceFirstSeenAt == DateTime.MinValue) _deviceFirstSeenAt = at;
    }
    public bool IsWorkstationLocked => SessionLocker.IsSessionLockedOrUnavailable();

    /// <summary>记录一次识别耗时样本（检测设备 + 识别置可解锁）并通知界面立即刷新；同一轮内重复触发自动去重。</summary>
    private void RecordDetectionSample(double elapsed, string reason)
    {
        if (elapsed < 0 || elapsed >= 600) return;
        var now = DateTime.Now;
        if ((now - _lastSampleAt).TotalSeconds < 1.5) return;
        _lastSampleAt = now;
        _cfg.LastDetectionSeconds = elapsed;
        _cfg.DetectionDurations.Add(elapsed);
        while (_cfg.DetectionDurations.Count > 30) _cfg.DetectionDurations.RemoveAt(0);
        try { _cfg.Save(); } catch { }
        _log.Debug($"识别耗时样本（{reason}）：{elapsed:0.0} 秒");
        StatsChanged?.Invoke();
    }

    /// <summary>跟踪锁屏 / 解锁切换：进入锁屏即开始新一轮检测计时；解锁不再记录识别耗时样本。</summary>
    private void CheckSessionTransition(DateTime now)
    {
        if ((now - _lastSessionCheck).TotalMilliseconds < 900) return;
        _lastSessionCheck = now;
        bool locked;
        try { locked = SessionLocker.IsSessionLockedOrUnavailable(); }
        catch { return; }
        if (locked == _sessionLocked) return;
        _sessionLocked = locked;
        if (locked)
        {
            _detectionStart = now;
            _deviceFirstSeenAt = DateTime.MinValue;
            Interlocked.Exchange(ref _forcePoll, 1);
            _log.Debug("已进入锁屏 / 登录界面，开始快速识别");
        }
        else
        {
            Interlocked.Exchange(ref _forcePoll, 1);
            _log.Debug("会话已解锁，恢复常规检测");
        }
    }

    /// <summary>锁屏前二次复核：延迟一小段时间后再次用全部信号源确认手机确实离开，避免蓝牙栈抖动误锁。</summary>
    private void ProcessPendingLock(DateTime now)
    {
        if (_pendingLockAt == DateTime.MinValue || now < _pendingLockAt) return;
        _pendingLockAt = DateTime.MinValue;
        bool stillGone = _state == PresenceState.Absent && !_paused && _cfg.AutoLock &&
                        _cfg.AuthorizedDevices.Count > 0 &&
                        (now - _lastAutoLock).TotalSeconds >= _cfg.AutoLockCooldownSec &&
                        !SessionLocker.IsSessionLockedOrUnavailable() &&
                        !StillPresentNow(_cfg.AuthorizedDevices.ToList(), now);
        if (!stillGone)
        {
            _log.Debug("锁屏前二次复核：手机仍在附近或状态已恢复，已取消本次锁屏");
            if (_state == PresenceState.Absent)
            {
                _absentHits = 0;
                _lastPresent = now;
                // 不刷新 _lastAnySignalAt：一手信号时间戳只由真实观测更新，避免状态机自证在场
            }
            return;
        }
        _lastAutoLock = now;
        _log.Info("手机已离开，自动锁屏");
        SessionLocker.LockWorkstation(_log);
    }

    public BluetoothMonitor(AppConfig cfg, Logger log)
    {
        _cfg = cfg;
        _log = log;
    }

    public void Start()
    {
        if (_cts != null) return;
        _paused = _cfg.Paused;
        _detectionStart = DateTime.Now;
        _deviceFirstSeenAt = DateTime.MinValue;
        _cts = new CancellationTokenSource();
        StartBleWatcher();
        _ = Task.Run(() => LoopAsync(_cts.Token));
        _log.Info("设备在场检测已启动");
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused)
            ResetDetectionClock();
        else
        {
            _detectionStart = DateTime.Now;
            _deviceFirstSeenAt = DateTime.MinValue;
        }
        try { _cfg.Paused = paused; _cfg.Save(); } catch { }
        _log.Info(L.Get(paused ? "log_paused" : "log_resumed"));
        SetDetail(paused ? L.Get("status_paused") : L.Get("status_detail_detecting"));
        // 关闭检测时立即写无效快照：不能等下一轮轮询，也不能让另一个进程刚写的「在场」快照继续放行解锁
        if (paused)
            InvalidatePresence(L.Get("status_paused"));
        else
            Interlocked.Exchange(ref _forcePoll, 1);
        // 检测开关变化立即通知界面与托盘：重点提示横幅与静态四色图标无需等待下一次轮询
        PresenceChanged?.Invoke(_state, _detail);
    }

    private void StartBleWatcher()
    {
        try
        {
            if (_bleWatcher != null)
            {
                try { _bleWatcher.Stop(); } catch { }
                _bleWatcher = null;
            }
            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Passive
            };
            watcher.Received += (_, e) =>
            {
                try
                {
                    var mac = Win32Bluetooth.FormatMac(e.BluetoothAddress);
                    var t = DateTime.Now;
                    _bleSignals[mac] = (e.RawSignalStrengthInDBm, t);
                    // 授权设备的广播一到就立刻复检，省去等待整个轮询周期（节流避免广播风暴）
                    if (e.RawSignalStrengthInDBm >= _cfg.LockRssiThreshold &&
                        (t - _bleFastAt).TotalMilliseconds >= 150 && IsAuthorizedMac(mac))
                    {
                        _bleFastAt = t;
                        // 真实收到授权设备的广播，才刷新「一手信号」时间戳；
                        // 缓存型链路状态必须配合这个窗口，避免手机关掉蓝牙后被缓存状态自证在场
                        _lastAnySignalAt = t;
                        Interlocked.Exchange(ref _forcePoll, 1);
                    }
                }
                catch { } // 授权列表正被界面线程修改时忽略本次广播，避免事件回调抛异常
            };
            watcher.Stopped += (_, e) =>
            {
                _log.Debug($"蓝牙广播监听已停止（原因：{e.Error}，将在下一次检测时自动恢复）");
            };
            watcher.Start();
            _bleWatcher = watcher;
            _log.Debug("蓝牙广播监听已启动");
        }
        catch (Exception ex)
        {
            _log.Debug("蓝牙广播监听不可用，使用链路检测：" + ex.Message);
        }
    }

    /// <summary>蓝牙适配器重启或睡眠唤醒后自动恢复广播监听，并清理过期信号缓存。</summary>
    private void EnsureBleWatcherHealthy()
    {
        try
        {
            var w = _bleWatcher;
            if (w == null || w.Status != BluetoothLEAdvertisementWatcherStatus.Started)
                StartBleWatcher();
        }
        catch (Exception ex)
        {
            _log.Debug("恢复蓝牙广播监听失败：" + ex.Message);
        }
        // 每 10 轮清理一次过期广播缓存，避免每秒遍历字典带来额外开销
        if (++_cleanupTick % 10 != 0) return;
        var cutoff = DateTime.Now.AddSeconds(-30);
        foreach (var key in _bleSignals.Keys)
        {
            if (_bleSignals.TryGetValue(key, out var sig) && sig.Seen < cutoff)
                _bleSignals.TryRemove(key, out _);
        }
        if (_devices.Count > 80)
        {
            var stale = DateTime.Now.AddMinutes(-5);
            var authKeys = _cfg.AuthorizedDevices
                .Select(d => new string(d.Mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant())
                .ToHashSet();
            foreach (var kv in _devices)
            {
                if (!authKeys.Contains(kv.Key) && kv.Value.LastSeen < stale)
                    _devices.TryRemove(kv.Key, out _);
            }
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _forcePoll, 0);
            try
            {
                EnsureBleWatcherHealthy();
                await PollOnceAsync(ct);
            }
            catch (Exception ex)
            {
                _log.Error("检测手机时出错：" + ex.Message);
            }
            // 新广播 / 探测重连成功后立即复检，不等轮询间隔
            if (Interlocked.CompareExchange(ref _forcePoll, 0, 1) == 1) continue;
            // 锁屏界面或尚未确认在场时进一步加快轮询，缩短靠近到可解锁的等待
            int interval = _sessionLocked || _state != PresenceState.Present
                ? Math.Max(150, _cfg.FastPollMs)
                : Math.Max(150, _cfg.PollIntervalMs);
            try { await Task.Delay(interval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>授权 MAC 判断（仅供 BLE 广播回调节流后调用）。</summary>
    private bool IsAuthorizedMac(string mac)
    {
        var key = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (key.Length != 12) return false;
        foreach (var d in _cfg.AuthorizedDevices)
            if (AuthorizedDevice.TryNormalize(d.Mac, out var norm) &&
                new string(norm.Where(char.IsAsciiHexDigit).ToArray()) == key) return true;
        return false;
    }

    /// <summary>
    /// 每轮直接以 config.json 为准读取检测闸门。客户端与 SYSTEM 后台监控是两个独立进程，
    /// 各自的 _paused 可能短暂不同步；只信配置文件才能杜绝「一个进程已关闭、另一个仍在写在场快照」。
    /// </summary>
    private static (bool Valid, bool Paused, bool AutoUnlock, bool Enabled) ReadGateConfig()
    {
        try
        {
            // AppConfig.Load 在配置缺失或损坏时会静默返回一份「全开」的默认配置。
            // 用签名校验先确认配置真实可读，损坏时保守拒绝而不是默认放行检测闸门。
            if (AppConfig.SettingsSignature() == "") return (false, false, false, false);
            var c = AppConfig.Load();
            return (true, c.Paused, c.AutoUnlock, c.Enabled);
        }
        catch { return (false, false, false, false); }
    }

    /// <summary>
    /// 检测关闭或蓝牙无线电不可用时立即短路：清空全部可能来自 Windows 蓝牙栈缓存的信号，
    /// 状态归零并写入无效快照，锁屏组件因此必然拒绝解锁。
    /// </summary>
    private void InvalidatePresence(string reason)
    {
        _bleSignals.Clear();
        _pokeOk.Clear();
        _lastConnectedAt.Clear();
        foreach (var d in _devices.Values)
        {
            d.Rssi = -127;
            d.LastSeen = DateTime.MinValue;
            d.InquirySeen = DateTime.MinValue;
            d.Connected = false;
        }
        _presentHits = 0;
        _absentHits = 0;
        _lastHardLinked = false;
        _lastAnySignalAt = DateTime.MinValue;
        _deviceFirstSeenAt = DateTime.MinValue;
        _pendingLockAt = DateTime.MinValue;
        _reconnecting = false;
        _reconnectAttempts = 0;
        _reconnectStartedAt = DateTime.MinValue;
        bool changed = _state != PresenceState.Unknown;
        _state = PresenceState.Unknown;
        SetDetail(reason);
        // content 变化会立即写入；之后相同内容由 PresenceStore 自身节流，避免每轮重复加密写盘
        PresenceStore.Write(new PresenceSnapshot
        {
            Mac = "", Name = "", State = "Unknown",
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            AutoSubmit = false, Enabled = false, RadioOk = false, SignalAt = SignalAtUnix
        });
        if (changed)
        {
            DevicesUpdated?.Invoke();
            PresenceChanged?.Invoke(PresenceState.Unknown, reason);
        }
    }

    private async Task PollOnceAsync(CancellationToken ct)
    {
        _pollCount++;
        bool pairedChanged = false;
        var now = DateTime.Now;
        var signalBefore = _lastAnySignalAt;

        CheckSessionTransition(now);
        ProcessPendingLock(now);

        // 硬闸门：检测关闭、后台检测被禁用或本机蓝牙无线电不可用时，绝不进入枚举/查询/探测，
        // 也不采信任何缓存的配对、连接或服务列表（这是「蓝牙关了还显示在场并解锁」的根因）
        var gate = ReadGateConfig();
        bool radio = Win32Bluetooth.IsRadioAvailable();
        bool radioChanged = radio != _radioAvailable;
        _radioAvailable = radio;
        _paused = gate.Paused || !gate.Valid;
        if (!gate.Valid || gate.Paused || !gate.Enabled || !radio)
        {
            InvalidatePresence(!gate.Valid || gate.Paused ? L.Get("status_paused") : L.Get("status_radio_off"));
            if (radioChanged) PresenceChanged?.Invoke(PresenceState.Unknown, _detail);
            return;
        }
        if (radioChanged) PresenceChanged?.Invoke(_state, _detail);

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

        // 2) 经典蓝牙查询：锁屏界面 / 尚未在场时更积极发现，已确认在场时降低频率避免阻塞快速轮询
        int inquiryEvery = _state == PresenceState.Present ? 16 : (_sessionLocked ? 6 : 8);
        if (_pollCount % inquiryEvery == 1)
        {
            try
            {
                var nearby = await Task.Run(() => Win32Bluetooth.InquiryNearby(1), ct);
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
                    // WSALookupServiceNext(NS_BTH) 返回的是 Windows 蓝牙「设备容器」列表，
                    // 已配对/已连接过的设备在手机蓝牙完全关闭后仍会长期出现在结果里。
                    // 因此这里只更新设备元数据，绝不刷新 InquirySeen / LastSeen / _lastAnySignalAt：
                    // 否则锁屏快速轮询会每 2 秒用缓存容器给自己续期，形成
                    // 「查询命中 → 一手信号 → evidenceFresh → 判定在场 → 解锁」的自证循环。
                    if (_devices.TryGetValue(key, out var prevInfo))
                    {
                        d.InquirySeen = prevInfo.InquirySeen;
                        d.LastSeen = prevInfo.LastSeen;
                    }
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

        // 4) 评估授权手机在场状态（靠近灵敏、离开稳健：双阈值滞回 + 链路瞬态容错）
        var auth = _cfg.AuthorizedDevices.ToList();
        AuthorizedDevice? best = null;
        bool seen = false;         // 明确在场：可解锁
        bool weakNearby = false;   // 迟滞区：信号偏弱或链路瞬态丢失，暂不计入「离开」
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
            DateTime lastSeen = info?.LastSeen ?? DateTime.MinValue;

            // 一手实时证据先于证据窗口计算。允许刷新 _lastAnySignalAt 的只有三类真实观测：
            // 授权设备 BLE 广播、有效 RSSI 采样、BluetoothGetDeviceInfo 实测的当前 ACL 连接。
            // 状态机结论与经典查询返回的设备容器缓存一律不得刷新，避免自证循环。
            bool signalFresh = rssi > -127 && (now - lastSeen).TotalSeconds <= 10;
            if (signalFresh) _lastAnySignalAt = now;

            // 实时同步配对状态与设备类别（授权时可能尚未配对，之后在系统蓝牙里配对成功）
            if (info != null)
            {
                if (dev.IsPaired != info.Paired) { dev.IsPaired = info.Paired; configDirty = true; }
                if (info.ClassOfDevice != 0 && dev.ClassOfDevice != info.ClassOfDevice)
                {
                    dev.ClassOfDevice = info.ClassOfDevice;
                    configDirty = true;
                }
            }

            // 实时刷新该设备的链路连接状态；容忍 Win32 偶发瞬态 false，防止误锁
            bool connected = info?.Connected == true;
            if (info != null && (dev.IsPaired || info.Paired))
            {
                var fresh = Win32Bluetooth.RefreshDevice(info.BluetoothAddress);
                if (fresh != null) connected = fresh.Value.Connected;
            }
            // 实测到授权手机当前链路连通，属于一手实时证据：已连接但静止的手机可能不再发广播，
            // 2.0 正是以该链路状态判定在场、手机关蓝牙后及时判离开。
            // 这里每轮由 Win32 实测刷新，不是状态机自证；手机蓝牙关闭后 fConnected 归零，
            // 本行立即停止执行，证据窗口与锁屏组件时间戳随之自然过期。
            if (connected) _lastAnySignalAt = now;
            bool evidenceFresh = (now - _lastAnySignalAt).TotalSeconds <= Math.Max(2, _cfg.FreshEvidenceWindowSec);
            if (connected && evidenceFresh) _lastConnectedAt[key] = now;
            bool linkLive = connected || (now - _lastConnectedAt.GetValueOrDefault(key)).TotalSeconds <= _cfg.LinkGraceSec;
            if (linkLive) linked = true;

            // 探测重连窗口：手机刚回到附近时快速恢复，离开后不会长时间拖住锁屏
            bool pokeFresh = _pokeOk.TryGetValue(key, out var pokeAt) &&
                             (now - pokeAt).TotalSeconds <= _cfg.PokeFreshSec;

            bool strongSignal = signalFresh && rssi >= _cfg.UnlockRssiThreshold;
            bool weakSignal = signalFresh && rssi >= _cfg.LockRssiThreshold;
            bool pairedOk = info?.Paired == true || dev.IsPaired;
            // BLE 广播是最新鲜、不可由系统缓存伪造的一手信号；锁屏界面下用它加速确认。
            // 经典蓝牙查询命中已不再作为证据：那只是 Windows 的设备容器缓存。
            bool freshBle = _bleSignals.TryGetValue(DeviceKeyExt.AuthMacFormat(key), out var ble) &&
                            (now - ble.Seen).TotalSeconds <= 3 && ble.Rssi >= _cfg.UnlockRssiThreshold;

            // 明确在场：严格模式必须先通过 Windows 配对校验，再结合真实链路 / 重连 / 强信号判断；
            // 未配对设备即使伪造授权 MAC 与强广播也不能被认定为授权手机在场。
            // 所有分支都受 evidenceFresh 约束（只由 BLE 广播 / 有效 RSSI / 实测链路连通刷新），
            // 手机蓝牙关闭后不再有任何缓存型状态能把自己续成「在场」。
            bool fastConfirm = _sessionLocked && freshBle;
            bool confirmed = pairedOk && evidenceFresh && (linkLive || pokeFresh || strongSignal ||
                (_cfg.StrictPairedOnly ? fastConfirm : freshBle));

            // 迟滞区：信号在解锁阈值与离开阈值之间波动时，不累积「离开」确认；
            // 严格模式下同样要求已配对且必须有一手信号，避免缓存状态无限拖住自动锁屏
            bool weakOk = _cfg.StrictPairedOnly ? pairedOk : true;
            bool inHysteresis = !confirmed && evidenceFresh &&
                ((weakOk && (weakSignal || freshBle)) || (pairedOk && pokeFresh));

            if (confirmed || inHysteresis)
            {
                dev.LastRssi = rssi;
                dev.LastSeen = now;
                // 这里绝不刷新 _lastAnySignalAt：否则状态机会自己给自己续期，
                // 手机蓝牙关闭后仍永远停留在「在场」
            }
            else
            {
                dev.LastRssi = -127;
            }
            if (confirmed)
            {
                seen = true;
                if (best == null || rssi > bestRssi)
                {
                    best = dev;
                    bestRssi = rssi;
                }
            }
            else if (inHysteresis)
            {
                weakNearby = true;
            }
        }

        // 识别耗时计时：起点仅由一手实时信号（BLE 广播 / 有效 RSSI / 实测链路连通）决定。
        // 本轮出现新信号即说明「检测到设备」，记下其精确时刻；无新信号则清空起点，
        // 等下次真正检测到设备时重新起算。等待设备靠近、锁屏界面停留均不计入。
        if (_lastAnySignalAt > signalBefore)
            MarkDeviceFirstSeen(_lastAnySignalAt);
        else
            _deviceFirstSeenAt = DateTime.MinValue;

        if (configDirty)
        {
            try { _cfg.Save(); } catch (Exception ex) { _log.Debug("保存配对状态失败：" + ex.Message); }
        }
        if (pairedChanged) DevicesUpdated?.Invoke();
        _lastHardLinked = linked;

        // 5) 状态机：靠近 1 次命中即响应；离开需连续确认 + 宽限 + 锁屏前二次复核
        bool enabled = _cfg.Enabled && !_paused;
        if (enabled && seen)
        {
            _presentHits++;
            _absentHits = 0;
            _lastPresent = now;
            // 绝不在此刷新 _lastAnySignalAt：状态机结论不是一手观测，刷新就会让
            // confirmed → seen → evidenceFresh → confirmed 形成自证循环，手机蓝牙关闭后永远在场
        }
        else if (enabled && weakNearby)
        {
            _presentHits = 0;
            _absentHits = 0;
        }
        else
        {
            _absentHits++;
            _presentHits = 0;
        }

        // 离开前的限时重连确认：手机仍在旁边但蓝牙瞬态抖动（链路重协商 / 广播暂停）时，
        // 先主动重连若干次；只有全部失败才判设备离线并进入原有锁屏流程，避免「先锁后连」误锁。
        // 注意：这里不改变任何一手信号与 CP 安全闸门，重连结果仍必须由真实射频证据验证。
        bool canReconnectCheck = enabled && _cfg.AutoLock && _cfg.PanWatchdog &&
                                 _cfg.AuthorizedDevices.Count > 0;
        int maxRetries = Math.Max(1, _cfg.ReconnectRetryCount);
        if (canReconnectCheck && _state == PresenceState.Present && !seen && !weakNearby)
        {
            if (!_reconnecting)
            {
                _reconnecting = true;
                _reconnectAttempts = 0;
                _reconnectStartedAt = now;
                _lastReconnect = DateTime.MinValue; // 立即发起第一次主动重连
                Interlocked.Exchange(ref _forcePoll, 1);
                _log.Debug($"信号暂时丢失，开始离开前重连确认（最多 {maxRetries} 次）");
            }
        }
        else if (_reconnecting)
        {
            _reconnecting = false;
            _reconnectAttempts = 0;
            _reconnectStartedAt = DateTime.MinValue;
        }

        // 兜底总时限：即使设备条目缺失导致探测任务无法启动，也不会无限拖住自动锁屏
        double reconnectBudgetSec = maxRetries * Math.Max(1, _cfg.ReconnectRetryIntervalSec) +
                                    Math.Max(2, _cfg.ProbeTimeoutMs / 1000) + 3;
        bool reconnectExhausted = !_reconnecting ||
                                  _reconnectAttempts >= maxRetries ||
                                  (now - _reconnectStartedAt).TotalSeconds >= reconnectBudgetSec;

        var newState = _state;
        if (enabled && _state != PresenceState.Present && _presentHits >= Math.Max(1, _cfg.PresentConfirmCount))
            newState = PresenceState.Present;
        else if (_state == PresenceState.Present)
        {
            bool absentEnough = reconnectExhausted &&
                                _absentHits >= Math.Max(1, _cfg.AbsentConfirmCount) &&
                                (now - _lastPresent).TotalSeconds >= _cfg.LockGraceSec;
            // 完全失去信号时的兜底也必须有逐步累积的「离开」证据，且不能重复锁屏，
            // 避免蓝牙栈一次瞬时抖动就误锁
            bool signalLostTooLong = reconnectExhausted && !_sessionLocked &&
                                     _absentHits >= Math.Max(2, _cfg.AbsentConfirmCount) &&
                                     (now - _lastPresent).TotalSeconds >= _cfg.SignalLossTimeoutSec &&
                                     (now - _lastAnySignalAt).TotalSeconds >= 5;
            if (absentEnough || signalLostTooLong)
                newState = PresenceState.Absent;
        }
        else if (enabled && _state == PresenceState.Unknown)
            newState = PresenceState.Absent;
        else if (!enabled)
            newState = PresenceState.Unknown;

        // 锁屏前二次复核：蓝牙栈瞬时抖动时取消本次锁屏，显著降低误锁概率
        if (newState == PresenceState.Absent && _state == PresenceState.Present &&
            _cfg.AuthorizedDevices.Count > 0 && _cfg.AutoLock && !_paused &&
            (now - _lastAutoLock).TotalSeconds >= _cfg.AutoLockCooldownSec &&
            !IsWorkstationLocked && StillPresentNow(auth, now))
        {
            _log.Debug("锁屏前复核：手机仍在附近，已取消本次锁屏");
            _absentHits = 0;
            _lastPresent = now;
            newState = PresenceState.Present;
        }

        if (newState != _state)
        {
            var prev = _state;
            _state = newState;
            if (newState == PresenceState.Absent)
            {
                _detectionStart = now;
                _deviceFirstSeenAt = DateTime.MinValue;
                _reconnecting = false;
                _reconnectAttempts = 0;
                _reconnectStartedAt = DateTime.MinValue;
            }
            else if (newState == PresenceState.Present && prev != PresenceState.Present)
            {
                // 识别耗时 = 检测设备总用时（开始检测 → 首次检测到设备）
                //          + 识别并置为可解锁用时（首次检测到设备 → 状态 Present）
                var detectSec = _deviceFirstSeenAt == DateTime.MinValue
                    ? 0 : Math.Max(0, (_deviceFirstSeenAt - _detectionStart).TotalSeconds);
                var recognizeSec = _deviceFirstSeenAt == DateTime.MinValue
                    ? 0 : Math.Max(0, (now - _deviceFirstSeenAt).TotalSeconds);
                RecordDetectionSample((now - _detectionStart).TotalSeconds,
                    $"检测 {detectSec:0.0} + 识别 {recognizeSec:0.0}");
                _deviceFirstSeenAt = DateTime.MinValue;
            }
            var msg = newState switch
            {
                PresenceState.Present => L.Fmt("log_present", best?.Name ?? L.Get("app_name")),
                PresenceState.Absent => _cfg.AuthorizedDevices.Count == 0
                    ? L.Get("log_no_auth") : L.Get("log_absent"),
                _ => L.Get("status_paused")
            };
            // 启动瞬间 Unknown -> Absent 属正常初始化，不输出「设备已离开」以免误导
            if (!(prev == PresenceState.Unknown && newState == PresenceState.Absent))
            {
                _log.Info(msg);
                PresenceChanged?.Invoke(_state, msg);
            }

            if (newState == PresenceState.Absent && prev == PresenceState.Present &&
                _cfg.AuthorizedDevices.Count > 0 && _cfg.AutoLock && !_paused &&
                (now - _lastAutoLock).TotalSeconds >= _cfg.AutoLockCooldownSec &&
                !IsWorkstationLocked)
            {
                // 不立即锁屏：短延迟后再用全部信号源做第二次复核（ProcessPendingLock）
                _pendingLockAt = now.AddMilliseconds(Math.Max(300, _cfg.DepartureRecheckMs));
                _log.Debug("检测到设备离开，等待锁屏前二次复核");
            }
        }

        _activeMac = best?.Mac ?? "";
        _activeRssi = bestRssi;
        var detail = _reconnecting
            ? L.Fmt("status_reconnect_detail", Math.Min(_reconnectAttempts, maxRetries), maxRetries)
            : _state switch
            {
                PresenceState.Present => L.Fmt("log_present", best?.Name ?? L.Get("app_name")),
                PresenceState.Absent => _cfg.AuthorizedDevices.Count == 0
                    ? L.Get("log_no_auth")
                    : L.Get("status_absent"),
                _ => _paused ? L.Get("status_paused") : L.Get("status_detecting")
            };
        SetDetail(detail);

        // 6) 写入供锁屏界面实时读取的在场状态
        PresenceStore.Write(new PresenceSnapshot
        {
            Mac = _state == PresenceState.Present ? _activeMac : "",
            Name = best?.Name ?? "",
            State = _state.ToString(),
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            AutoSubmit = _cfg.AutoSubmitCredential && gate.AutoUnlock,
            // 快照闸门严格以 config.json 与无线电实测为准，不依赖进程内可能滞后的 _cfg / _paused
            Enabled = gate.Valid && gate.Enabled && gate.AutoUnlock && !gate.Paused && radio,
            RadioOk = radio,
            // 仅作状态展示：锁屏组件不会因 Reconnecting 放行解锁，仍须通过 SignalAt 8 秒时效闸门
            Reconnecting = _reconnecting,
            // 与 State / Enabled 并列交给锁屏组件独立复核：手机蓝牙关闭后不再有真实射频信号，
            // 该时间戳随即过期，即使状态机残留 Present 也无法通过 GetSerialization
            SignalAt = SignalAtUnix
        });

        // 7) 自动重连：手机重开蓝牙后 Windows 不会自动重连，主动探测把链路拉起，成功后立即复检；
        // 离开确认阶段使用更紧凑的重连间隔，全部失败后才判定设备离线
        bool needPoke = _reconnecting || _state != PresenceState.Present || !_lastHardLinked;
        int pokeGap = _reconnecting
            ? Math.Max(1, _cfg.ReconnectRetryIntervalSec)
            : Math.Max(2, _cfg.ReconnectIntervalSec);
        if (_cfg.PanWatchdog && _cfg.Enabled && !_paused && needPoke &&
            (now - _lastReconnect).TotalSeconds >= pokeGap)
        {
            _lastReconnect = now;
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

    /// <summary>锁屏前的最后一次实时复核，确认手机确实已离开。</summary>
    private bool StillPresentNow(List<AuthorizedDevice> auth, DateTime now)
    {
        // 无线电不可用或已无一手信号时，缓存的连接状态不能构成「仍在附近」的证据
        if (!Win32Bluetooth.IsRadioAvailable()) return false;
        if ((now - _lastAnySignalAt).TotalSeconds > Math.Max(2, _cfg.FreshEvidenceWindowSec)) return false;
        foreach (var dev in auth)
        {
            if (!AuthorizedDevice.TryNormalize(dev.Mac, out var norm)) continue;
            var key = new string(norm.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
            _devices.TryGetValue(key, out var info);
            bool pairedOk = dev.IsPaired || info?.Paired == true;
            // 严格模式下未配对设备的广播不能作为「仍在附近」的复核依据
            if (_cfg.StrictPairedOnly && !pairedOk) continue;

            // 静止的已连接手机可能已不再发送广播，但实测 fConnected / 连接宽限仍证明它在场；
            // 手机蓝牙关闭后两者一起消失，开头的一手证据窗口也会随即过期，不会取消自动锁屏。
            if (_pokeOk.TryGetValue(key, out var pokeAt) && (now - pokeAt).TotalSeconds <= 8)
                return true;
            if ((now - _lastConnectedAt.GetValueOrDefault(key)).TotalSeconds <= _cfg.LinkGraceSec)
                return true;
            if (info != null && info.BluetoothAddress != 0)
            {
                try
                {
                    var fresh = Win32Bluetooth.RefreshDevice(info.BluetoothAddress);
                    if (fresh?.Connected == true) return true;
                }
                catch { }
            }
            // 新鲜 BLE 广播 / 有效 RSSI 同样可作为「仍在附近」的实时复核依据
            if (_bleSignals.TryGetValue(DeviceKeyExt.AuthMacFormat(key), out var sig) &&
                (now - sig.Seen).TotalSeconds <= 3.5 && sig.Rssi >= _cfg.LockRssiThreshold)
                return true;
            if (info != null && info.Rssi > -127 &&
                (now - info.LastSeen).TotalSeconds <= 3.5 && info.Rssi >= _cfg.LockRssiThreshold)
                return true;
        }
        return false;
    }

    /// <summary>对已配对手机做一次 RFCOMM 服务查询，强制建立蓝牙 ACL 链路（成功即视为在附近）。</summary>
    private async Task PokeDeviceAsync(ulong address, string key, string name)
    {
        // 适配器已关闭时 WinRT 仍可能返回缓存设备对象与缓存服务列表，直接跳过避免自证在场
        if (!Win32Bluetooth.IsRadioAvailable()) return;
        if (Interlocked.CompareExchange(ref _poking, 1, 0) != 0) return;
        try
        {
            var bt = await BluetoothDevice.FromBluetoothAddressAsync(address);
            if (bt == null)
            {
                if (_reconnecting) _reconnectAttempts++;
                _log.Debug($"蓝牙探测重连 [{name}]：系统中未找到该设备");
                return;
            }
            var task = bt.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask();
            var done = await Task.WhenAny(task, Task.Delay(Math.Max(600, _cfg.ProbeTimeoutMs)));
            if (done != task)
            {
                if (_reconnecting) _reconnectAttempts++;
                _log.Debug($"连接探测 [{name}]：手机暂无响应");
                return;
            }
            var res = await task;
            bool live = res.Services.Count > 0 || bt.ConnectionStatus == BluetoothConnectionStatus.Connected;
            // 手机蓝牙关闭后 WinRT 仍会返回缓存的设备对象与缓存 SDP 服务列表（日志里表现为
            // 「已连上手机」），因此探测结果只在窗口内确实收到过射频一手信号时才允许采信。
            bool radioEvidence = (DateTime.Now - _lastAnySignalAt).TotalSeconds <=
                                 Math.Max(2, _cfg.FreshEvidenceWindowSec);
            if (live && radioEvidence)
            {
                _reconnectAttempts = 0;
                bool wasLive = _pokeOk.TryGetValue(key, out var prev) && (DateTime.Now - prev).TotalSeconds <= 12;
                _pokeOk[key] = DateTime.Now;
                Interlocked.Exchange(ref _forcePoll, 1); // 立即复检，缩短靠近到可解锁的等待
                if (!wasLive) _log.Debug($"连接探测 [{name}]：已连上手机");
            }
            else
            {
                if (_reconnecting) _reconnectAttempts++;
                _log.Debug(live
                    ? $"连接探测 [{name}]：结果为系统缓存且无射频一手信号，已忽略"
                    : $"连接探测 [{name}]：手机暂无响应");
            }
        }
        catch (Exception ex)
        {
            if (_reconnecting) _reconnectAttempts++;
            _log.Debug($"蓝牙探测重连 [{name}] 异常：{ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _poking, 0);
        }
    }

    private void SetDetail(string detail)
    {
        if (_detail == detail) return;
        _detail = detail;
        DetailChanged?.Invoke();
    }

    /// <summary>前台手动锁屏入口：转交独立进程，避免在 UI 线程同步调用导致卡死。</summary>
    public static void LockWorkStation() => SessionLocker.RequestInteractiveLock();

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
