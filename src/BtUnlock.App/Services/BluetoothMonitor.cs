using System.Collections.Concurrent;
using System.Text.Json;
using BtUnlock.Core;
using BtUnlock.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;

namespace BtUnlock.Services;

/// <summary>
/// 蓝牙扫描与检测调度。
/// - SYSTEM 后台代理（isAuthority=true）：唯一在场判定与自动锁屏执行者，写 presence.bin 与 state.json，绝不写 config.json。
/// - WPF 客户端（isAuthority=false）：仅扫描设备与展示状态，不写 presence.bin / state.json，不自动锁屏；config.json 仅由客户端写。
/// 判定算法在 BtUnlock.Core.PresenceStateMachine 中，为可单元测试的纯状态机。
/// </summary>
public sealed class BluetoothMonitor : IDisposable
{
    private readonly AppConfig _cfg;
    private readonly Logger _log;
    private readonly bool _isAuthority;
    private BluetoothLEAdvertisementWatcher? _bleWatcher;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<string, (int Rssi, DateTime Seen)> _bleSignals = new();
    private readonly ConcurrentDictionary<string, DiscoveredDevice> _devices = new();

    private PresenceState _state = PresenceState.Unknown;
    // 状态机状态是重连计数与在场判定的唯一来源：轮询线程与异步探测线程均通过 _machineLock 做函数式更新
    private readonly object _machineLock = new();
    private PresenceMachineState _machine = new();
    private PresenceMachineState MachineState { get { lock (_machineLock) return _machine; } set { lock (_machineLock) _machine = value; } }
    private DateTime _lastReconnect = DateTime.MinValue;
    private readonly ConcurrentDictionary<string, DateTime> _lastConnectedAt = new();
    private readonly ConcurrentDictionary<string, DateTime> _pokeOk = new();
    private readonly AgentState _agentState;
    private int _poking;
    private int _forcePoll;
    private bool _lastHardLinked;
    private int _pollCount;
    private string _activeMac = "";
    private int _activeRssi = -127;
    private bool _paused;
    // 识别耗时只由后台权威代理用单调时钟计时并写入 state.json；客户端只读展示
    // 口径：锁屏开始检测 → 检测到设备 → presence.bin 置为可解锁（与 CP 放行条件一致）
    private readonly DetectionStats _stats = new();
    private bool _lockCycleActive;
    private bool _lockCycleSampled;
    private bool _lastSnapshotUnlockable;
    private int _cleanupTick;
    private DateTime _lastSessionCheck = DateTime.MinValue;
    private bool _sessionLocked;
    private DateTime _bleFastAt = DateTime.MinValue;
    private bool _radioAvailable = true;
    // 最近一次在场状态切换时间：用于判定「在场且稳定」，避免在刚连上/刚离开时降频
    private DateTime _lastStateChangeAt = DateTime.MinValue;
    // 仅用于界面展示的去抖状态：连续 3 秒才显示重连文案，显示后至少保持 2 秒；不影响解锁判定
    private readonly ReconnectTextDebouncer _uiDebouncer = new();
    private int _uiReconnectAttempts;
    private bool _uiDepartureWarning;
    // 仅 SYSTEM 代理投递桌面离场气泡，防刷屏；与解锁判定和自动锁屏无关
    private bool _lastDepartureWarning;
    private bool _departureNoticeActive;
    private DateTime _lastDepartureNotice = DateTime.MinValue;
    // 客户端只读 state.json：统计签名变化立即推送界面刷新，避免等 UI 定时器
    private DetectionStatsView.Signature _lastStatsSignature;

    public event Action<PresenceState, string>? PresenceChanged;
    public event Action? DevicesUpdated;
    public event Action? StatsChanged;

    public PresenceState State => _state;
    public bool Paused => _paused;
    public bool RadioAvailable => _radioAvailable;
    public bool Reconnecting => MachineState.Reconnecting;
    public int ReconnectAttempts => MachineState.ReconnectAttempts;
    /// <summary>界面展示用重连状态：仅在去抖通过时置位，不影响解锁判定。</summary>
    public bool UiReconnecting => _uiDebouncer.Visible;
    /// <summary>检测不到设备满 5 秒后的离场预警：当前状态显示「设备已离场 · 即将锁定」。</summary>
    public bool UiDepartureWarning => _uiDepartureWarning;
    public int ReconnectRetryCount => Math.Max(1, _cfg.ReconnectRetryCount);
    private long SignalAtUnix => MachineState.LastAnySignalAt == default
        ? 0 : new DateTimeOffset(MachineState.LastAnySignalAt).ToUnixTimeSeconds();
    public string ActiveMac => _activeMac;
    public int ActiveRssi => _activeRssi;
    public ICollection<DiscoveredDevice> Devices => _devices.Values;
    /// <summary>识别耗时统计的唯一可见来源：代理用 _agentState，客户端只读 state.json。</summary>
    private AgentState VisibleStats => _isAuthority ? _agentState : AgentStateStore.Load();
    public double LastDetectionSeconds => VisibleStats.LastDetectionSeconds;
    public double AverageDetectionSeconds
    {
        get
        {
            var list = VisibleStats.DetectionDurations;
            return list.Count > 0 ? list.Average() : -1;
        }
    }
    public int DetectionCount => VisibleStats.DetectionDurations.Count;
    /// <summary>代理权威的实时检测计时；来自 state.json 中的检测起点，无进行中检测时为 0。</summary>
    public double CurrentDetectionSeconds
    {
        get
        {
            var st = VisibleStats;
            // 置为可解锁后冻结在该终点，提交前的停留时间不继续累加
            if (st.DetectionLiveSeconds > 0)
                return Math.Min(st.DetectionLiveSeconds, DetectionStats.MaxSampleSeconds);
            long startMs = st.DetectionStartUnixMs;
            if (startMs <= 0) return 0;
            double sec = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - startMs) / 1000.0;
            return sec < 0 ? 0 : Math.Min(sec, DetectionStats.MaxSampleSeconds);
        }
    }
    /// <summary>锁屏 / 登录界面当前是否可解锁；桌面恒为 false，数据以代理 state.json 为准。</summary>
    public bool LockScreenUnlockable => IsWorkstationLocked && VisibleStats.LockScreenUnlockable;

    public void ResetDetectionClock()
    {
        // 手动重扫只重置在场确认计数，不重启锁屏识别耗时周期
        MachineState = MachineState with { PresentHits = 0 };
        StatsChanged?.Invoke();
    }

    public bool IsWorkstationLocked => SessionLocker.IsSessionLockedOrUnavailable();

    /// <summary>权威代理当前是否确实处于锁屏 / 登录界面：桌面常驻阶段恒为 false。</summary>
    private bool LockScreenContext => _sessionLocked && IsWorkstationLocked;

    /// <summary>进入锁屏 / 登录界面后启动一次锁屏识别计时（统计的唯一合法起点）。</summary>
    private void StartDetectionCycle(string reason)
    {
        if (!_isAuthority || !StatusPresentation.IsDetectionCycleAllowed(IsWorkstationLocked, _paused, _radioAvailable)) return;
        var tick = Environment.TickCount64;
        _stats.Start(tick);
        _lockCycleActive = true;
        _lockCycleSampled = false;
        _lastSnapshotUnlockable = false;
        if (_isAuthority)
        {
            _agentState.DetectionStartUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _agentState.DetectionLiveSeconds = 0;
            _agentState.LockScreenUnlockable = false;
            AgentStateStore.Save(_agentState);
        }
        _log.Debug("开始识别计时：" + reason);
        StatsChanged?.Invoke();
    }

    /// <summary>会话解锁、暂停或蓝牙关闭：作废本次锁屏周期，不计样本。
    /// 若会话已解锁且放行快照此前已写出，说明 CP 已读到放行快照并完成解锁，立即补记样本避免丢样本。</summary>
    private void CancelDetectionCycle(string reason, bool snapshotAlreadyDelivered = false)
    {
        if (snapshotAlreadyDelivered && _lockCycleActive && _stats.Running && _stats.UnlockableSnapshotWritten)
        {
            CompleteDetectionCycle(reason + "（放行快照已生效）");
            return;
        }
        _stats.Cancel();
        _lockCycleActive = false;
        _lockCycleSampled = false;
        _lastSnapshotUnlockable = false;
        if (_isAuthority && (_agentState.DetectionStartUnixMs != 0 ||
                             _agentState.DetectionLiveSeconds != 0 ||
                             _agentState.LockScreenUnlockable))
        {
            _agentState.DetectionStartUnixMs = 0;
            _agentState.DetectionLiveSeconds = 0;
            _agentState.LockScreenUnlockable = false;
            AgentStateStore.Save(_agentState);
        }
        _log.Debug("识别计时已作废：" + reason);
        StatsChanged?.Invoke();
    }

    /// <summary>
    /// 原子检测过程异常中止（设备突然下线/不在场、链路丢失、放行条件失效、检测抛异常）：
    /// 废弃本次已累计的起点与检测/识别分段，从当前时刻重新起算一次完整原子过程，不写样本。
    /// 只有「点击提交进入桌面前最后一次」完整原子过程才会计入样本；state.json 的计时起点同步重启，
    /// 客户端实时检测耗时立即归零重计。
    /// </summary>
    private void RestartDetectionCycle(string reason)
    {
        if (!_isAuthority || !StatusPresentation.IsDetectionCycleAllowed(LockScreenContext, _paused, _radioAvailable)) return;
        var tick = Environment.TickCount64;
        _stats.Restart(tick);
        _lockCycleActive = true;
        _lockCycleSampled = false;
        _lastSnapshotUnlockable = false;
        _agentState.DetectionStartUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _agentState.DetectionLiveSeconds = 0;
        _agentState.LockScreenUnlockable = false;
        AgentStateStore.Save(_agentState);
        _log.Debug("检测耗时原子过程已重启：" + reason);
        StatsChanged?.Invoke();
    }

    /// <summary>
    /// 完成一次锁屏识别：终点是「最后一次把状态置为可解锁」的瞬间，
    /// 提交解锁前在可解锁界面停留的时间一律不计入；只有异常才会废弃并重起整个原子过程。
    /// </summary>
    private void CompleteDetectionCycle(string reason)
    {
        var endTick = _stats.UnlockableTickMs;
        var detectSec = _stats.DetectionPhaseSeconds;
        var recognizeSec = _stats.RecognitionPhaseSeconds(endTick);
        reason = $"{reason}（检测 {detectSec:0.0} + 识别 {recognizeSec:0.0}）";
        bool accepted = _stats.Complete();
        _lockCycleActive = false;
        _lockCycleSampled = true;
        if (_isAuthority)
        {
            _agentState.DetectionStartUnixMs = 0;
            _agentState.DetectionLiveSeconds = 0;
            if (accepted)
            {
                _agentState.LastDetectionSeconds = _stats.LastSeconds;
                _agentState.DetectionDurations.Add(_stats.LastSeconds);
                while (_agentState.DetectionDurations.Count > 30) _agentState.DetectionDurations.RemoveAt(0);
                _log.Debug($"识别耗时样本（{reason}）：{_stats.LastSeconds:0.0} 秒");
            }
            else _log.Debug($"识别耗时样本已丢弃（异常耗时）：{reason}");
            AgentStateStore.Save(_agentState);
        }
        StatsChanged?.Invoke();
    }

    private void CheckSessionTransition(DateTime now)
    {
        if (!_isAuthority) return;
        // 250ms 粒度足够捕捉锁屏起点；SessionLocker 用 200ms WTS 会话缓存，不枚举进程，
        // 保证 3~5 秒短锁屏周期也能及时起算识别计时
        if ((now - _lastSessionCheck).TotalMilliseconds < 250) return;
        _lastSessionCheck = now;
        bool locked;
        try { locked = SessionLocker.IsSessionLockedOrUnavailable(); }
        catch { return; }
        if (locked == _sessionLocked) return;
        _sessionLocked = locked;
        if (locked)
        {
            StartDetectionCycle("进入锁屏 / 登录界面");
            Interlocked.Exchange(ref _forcePoll, 1);
            _log.Debug("已进入锁屏 / 登录界面，开始快速识别");
        }
        else
        {
            CancelDetectionCycle("会话已解锁", snapshotAlreadyDelivered: true);
            if (_agentState.LockScreenUnlockable || _agentState.DetectionLiveSeconds != 0)
            {
                _agentState.LockScreenUnlockable = false;
                _agentState.DetectionLiveSeconds = 0;
                AgentStateStore.Save(_agentState);
            }
            // 进入桌面后立即清除锁屏放行快照：桌面只存在「可锁定」语义，
            // 不允许残留可解锁状态供下一次锁屏直接重放，也不能继续跑识别耗时原子过程。
            PresenceStore.WriteNow(new PresenceSnapshot
            {
                Mac = "", Name = "", State = _state.ToString(),
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                AutoSubmit = false, Enabled = false, RadioOk = _radioAvailable,
                Connected = false, Reconnecting = false, SignalAt = 0
            });
            Interlocked.Exchange(ref _forcePoll, 1);
            _log.Debug("会话已解锁，恢复常规检测（已清除可解锁快照）");
        }
    }

    public BluetoothMonitor(AppConfig cfg, Logger log, bool isAuthority)
    {
        _cfg = cfg;
        _log = log;
        _isAuthority = isAuthority;
        _agentState = _isAuthority ? AgentStateStore.Load() : new AgentState();
        if (_isAuthority)
        {
            if (_agentState.Version < 6)
            {
                // 旧口径（含 CP 400ms 复检窗口）一次性清空，避免新旧口径混杂影响平均值
                _agentState.DetectionDurations.Clear();
                _agentState.LastDetectionSeconds = -1;
                _agentState.DetectionStartUnixMs = 0;
                _agentState.DetectionLiveSeconds = 0;
                _agentState.LockScreenUnlockable = false;
                _agentState.Version = 6;
                AgentStateStore.Save(_agentState);
            }
            _stats.Restore(_agentState.DetectionDurations, _agentState.LastDetectionSeconds);
            // 上次进程遗留的进行中起点与可解锁标记作废；本次锁屏周期由 CheckSessionTransition 重新起算
            if (_agentState.DetectionStartUnixMs != 0 || _agentState.DetectionLiveSeconds != 0 ||
                (_agentState.LockScreenUnlockable && !IsWorkstationLocked))
            {
                _agentState.DetectionStartUnixMs = 0;
                _agentState.DetectionLiveSeconds = 0;
                _agentState.LockScreenUnlockable = false;
                AgentStateStore.Save(_agentState);
            }
        }
    }

    public void Start()
    {
        if (_cts != null) return;
        _paused = _cfg.Paused;
        // 锁屏起点由首轮 CheckSessionTransition 判定（覆盖「开机后进入锁屏界面」场景），
        // 不在启动时无条件起算，避免开机未锁屏时把桌面常驻时间混入统计。
        _cts = new CancellationTokenSource();
        StartBleWatcher();
        _ = Task.Run(() => LoopAsync(_cts.Token));
        _log.Info(_isAuthority ? "后台在场检测已启动" : "客户端设备扫描已启动");
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused) CancelDetectionCycle("检测已暂停");
        else if (_isAuthority && LockScreenContext) StartDetectionCycle("锁屏中恢复检测");
        // config.json 仅由客户端写；后台代理只通过配置签名感知变化
        if (!_isAuthority)
        {
            try { _cfg.Paused = paused; _cfg.Save(); } catch { }
        }
        _log.Info(L.Get(paused ? "log_paused" : "log_resumed"));
        if (paused) InvalidatePresence(L.Get("status_paused"));
        else Interlocked.Exchange(ref _forcePoll, 1);
        PresenceChanged?.Invoke(_state, "");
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
                    // BLE 广播只触发快速复检，绝不直接刷新一手连接证据或判定在场
                    if (e.RawSignalStrengthInDBm >= _cfg.LockRssiThreshold &&
                        (t - _bleFastAt).TotalMilliseconds >= 150 && IsAuthorizedMac(mac))
                    {
                        _bleFastAt = t;
                        Interlocked.Exchange(ref _forcePoll, 1);
                    }
                }
                catch { }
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

    private void EnsureBleWatcherHealthy()
    {
        try
        {
            var w = _bleWatcher;
            if (w == null || w.Status != BluetoothLEAdvertisementWatcherStatus.Started)
                StartBleWatcher();
        }
        catch (Exception ex) { _log.Debug("恢复蓝牙广播监听失败：" + ex.Message); }
        if (++_cleanupTick % 10 != 0) return;
        var cutoff = DateTime.Now.AddSeconds(-30);
        foreach (var key in _bleSignals.Keys)
            if (_bleSignals.TryGetValue(key, out var sig) && sig.Seen < cutoff)
                _bleSignals.TryRemove(key, out _);
        if (_devices.Count > 80)
        {
            var stale = DateTime.Now.AddMinutes(-5);
            var authKeys = _cfg.AuthorizedDevices
                .Select(d => new string(d.Mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant())
                .ToHashSet();
            foreach (var kv in _devices)
                if (!authKeys.Contains(kv.Key) && kv.Value.LastSeen < stale)
                    _devices.TryRemove(kv.Key, out _);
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
                // 任何异常都按「拒绝解锁」处理：清空本地信号并写无效快照（仅代理写）
                _log.Error("检测手机时出错：" + ex.Message);
                InvalidatePresence(L.Get("status_detecting"));
                // 异常打断原子过程：从当前时刻重新起算，异常前的中间耗时全部作废
                if (_isAuthority) RestartDetectionCycle("检测过程出现异常");
            }
            if (Interlocked.CompareExchange(ref _forcePoll, 0, 1) == 1) continue;
            // 只在「在场且连续稳定 3 秒以上、链路实测连通、无离场预警与重连」时降频；
            // 锁屏识别与离场 5+4 秒确认阶段始终维持原速，不改变任何判定与锁屏时序
            bool workstationLocked = _sessionLocked || IsWorkstationLocked;
            bool reconnecting = MachineState.Reconnecting || _uiDebouncer.Visible;
            bool stablePresent = _state == PresenceState.Present && _lastHardLinked &&
                                 !_uiDepartureWarning && !reconnecting &&
                                 _lastStateChangeAt != DateTime.MinValue &&
                                 (DateTime.Now - _lastStateChangeAt).TotalSeconds >= 3;
            int interval = PollingIntervalPolicy.NextInterval(
                _cfg.FastPollMs, _cfg.PollIntervalMs, workstationLocked,
                _state == PresenceState.Present, _uiDepartureWarning, reconnecting, stablePresent);
            try { await Task.Delay(interval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private bool IsAuthorizedMac(string mac)
    {
        var key = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (key.Length != 12) return false;
        foreach (var d in _cfg.AuthorizedDevices)
            if (AuthorizedDevice.TryNormalize(d.Mac, out var norm) &&
                new string(norm.Where(char.IsAsciiHexDigit).ToArray()) == key) return true;
        return false;
    }

    private sealed record GateConfig(
        bool Valid, bool Enabled, bool Paused, bool AutoUnlock, bool AutoLock,
        bool RequireConnectedLink, bool StrictPairedOnly, bool PanWatchdog,
        int UnlockRssiThreshold, int LockRssiThreshold, int FreshEvidenceWindowSec,
        int LinkGraceSec, int PokeFreshSec, int PresentConfirmCount, int AbsentConfirmCount,
        int LockGraceSec, int SignalLossTimeoutSec, int AutoLockCooldownSec,
        int ReconnectRetryCount, int ReconnectRetryIntervalSec, int ProbeTimeoutMs,
        int DepartureWarningSec, int LockCountdownSec,
        bool AutoSubmitCredential);

    /// <summary>只读解析 config.json；任何异常/缺失一律保守返回 Valid=false（拒绝解锁），绝不在代理侧写配置。</summary>
    private static GateConfig InvalidGate() => new(false, false, false, false, false,
        true, true, false, -70, -85, 10, 5, 12, 1, 4, 5, 15, 10, 3, 2, 1500, 5, 4, false);

    private static GateConfig GateFromConfig(AppConfig c) => new(
        true, c.Enabled, c.Paused, c.AutoUnlock, c.AutoLock,
        c.RequireConnectedLink, c.StrictPairedOnly, c.PanWatchdog,
        c.UnlockRssiThreshold, c.LockRssiThreshold, c.FreshEvidenceWindowSec,
        c.LinkGraceSec, c.PokeFreshSec, c.PresentConfirmCount, c.AbsentConfirmCount,
        c.LockGraceSec, c.SignalLossTimeoutSec, c.AutoLockCooldownSec,
        c.ReconnectRetryCount, c.ReconnectRetryIntervalSec, c.ProbeTimeoutMs,
        c.DepartureWarningSec, c.LockCountdownSec, c.AutoSubmitCredential);

    /// <summary>只读配置缓存：仅在 config.json 变化时重新解析；读取失败一律 InvalidGate()（拒绝解锁），绝不在代理侧写配置。</summary>
    private static GateConfig ReadGate()
    {
        var (cfg, _, valid) = AppConfig.LoadCachedWithSignature();
        return valid ? GateFromConfig(cfg) : InvalidGate();
    }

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
        MachineState = new PresenceMachineState();
        _uiDebouncer.Reset();
        _uiReconnectAttempts = 0;
        _uiDepartureWarning = false;
        _lastSnapshotUnlockable = false;
        _lastHardLinked = false;
        bool changed = _state != PresenceState.Unknown;
        _state = PresenceState.Unknown;
        if (_isAuthority)
        {
            if (_agentState.DepartureWarning || _agentState.LockScreenUnlockable ||
                _agentState.DetectionLiveSeconds != 0)
            {
                _agentState.DepartureWarning = false;
                _agentState.LockScreenUnlockable = false;
                _agentState.DetectionLiveSeconds = 0;
                AgentStateStore.Save(_agentState);
            }
            PresenceStore.Write(new PresenceSnapshot
            {
                Mac = "", Name = "", State = "Unknown",
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                AutoSubmit = false, Enabled = false, RadioOk = false, Connected = false, SignalAt = 0
            });
        }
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
        var signalBefore = MachineState.LastAnySignalAt;

        CheckSessionTransition(now);

        GateConfig gate = ReadGate();
        bool radio = Win32Bluetooth.IsRadioAvailable();
        bool radioChanged = radio != _radioAvailable;
        _radioAvailable = radio;
        _paused = gate.Paused || !gate.Valid;
        if (!gate.Valid || gate.Paused || !gate.Enabled || !radio)
        {
            if (_isAuthority && _stats.Running)
                CancelDetectionCycle(!gate.Valid || gate.Paused ? "检测已暂停" : "蓝牙无线电关闭");
            InvalidatePresence(!gate.Valid || gate.Paused ? L.Get("status_paused") : L.Get("status_radio_off"));
            if (radioChanged) PresenceChanged?.Invoke(PresenceState.Unknown, "");
            return;
        }
        // 从暂停 / 无线电关闭恢复且仍处于锁屏界面时，重新起算本次锁屏检测周期；
        // 桌面常驻阶段不启动原子过程，也不产生识别耗时样本
        if (_isAuthority && LockScreenContext && !_lockCycleActive && !_lockCycleSampled)
            StartDetectionCycle("锁屏中恢复检测");
        if (radioChanged) PresenceChanged?.Invoke(_state, "");

        // 1) 已配对设备（含 Win32 实时 fConnected）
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
            _devices[key] = d;
            pairedChanged = true;
        }

        // 2) 经典蓝牙查询：仅更新设备元数据，绝不作为在场证据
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
                        if (string.IsNullOrEmpty(d.Name)) d.Name = old.Name;
                        d.InquirySeen = old.InquirySeen;
                        d.LastSeen = old.LastSeen;
                    }
                    _devices[key] = d;
                    pairedChanged = true;
                }
            }
            catch (Exception ex) { _log.Debug("蓝牙查询失败：" + ex.Message); }
        }

        // 3) BLE 广播合并（只刷新设备信号展示，不判定在场）
        foreach (var (mac, sig) in _bleSignals)
        {
            if ((now - sig.Seen).TotalSeconds > 10) continue;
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

        // 4) 构造纯状态机输入：所有授权设备的实测观测
        var auth = _cfg.AuthorizedDevices.ToList();
        // 取消授权时立即清除该设备的连接历史，宽限不再生效
        var authorizedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dev in auth)
            if (AuthorizedDevice.TryNormalize(dev.Mac, out var norm))
                authorizedKeys.Add(new string(norm.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant());
        foreach (var key in _lastConnectedAt.Keys)
            if (!authorizedKeys.Contains(key)) _lastConnectedAt.TryRemove(key, out _);
        var observations = new List<DeviceObservation>();
        var obsByKey = new Dictionary<string, DeviceObservation>(StringComparer.Ordinal);
        bool pairingDirty = false;
        foreach (var dev in auth)
        {
            if (!AuthorizedDevice.TryNormalize(dev.Mac, out var norm)) continue;
            var key = new string(norm.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
            _devices.TryGetValue(key, out var info);
            var rssi = info?.Rssi ?? -127;
            var lastSeen = info?.LastSeen ?? DateTime.MinValue;
            bool connected = info?.Connected == true;
            if (info != null && (dev.IsPaired || info.Paired))
            {
                try
                {
                    var fresh = Win32Bluetooth.RefreshDevice(info.BluetoothAddress);
                    if (fresh != null) connected = fresh.Value.Connected;
                }
                catch (Exception ex) { connected = false; _log.Debug("读取设备链路状态失败：" + ex.Message); }
            }
            // 配对状态与设备类别变化写入 state.json（代理）或仅内存展示（客户端），绝不写 config.json
            if (info != null && (dev.IsPaired != info.Paired || (info.ClassOfDevice != 0 && dev.ClassOfDevice != info.ClassOfDevice)))
            {
                pairingDirty = true;
                if (_isAuthority)
                {
                    _agentState.PairingStatus[key] = new DevicePairingState
                    {
                        IsPaired = info.Paired,
                        ClassOfDevice = info.ClassOfDevice
                    };
                }
            }
            if (connected && (info?.Paired == true || dev.IsPaired))
                _lastConnectedAt[key] = now;

            string bleKey = DeviceKeyExt.AuthMacFormat(key);
            DateTime? bleSeen = _bleSignals.TryGetValue(bleKey, out var ble) ? ble.Seen : null;
            int bleRssi = bleSeen.HasValue ? ble.Rssi : -127;
            var obs = new DeviceObservation(
                Key: key,
                Authorized: true,
                Paired: info?.Paired == true,
                ConfigPaired: dev.IsPaired,
                Connected: connected,
                Rssi: rssi,
                LastSeen: lastSeen,
                BleSeen: bleSeen,
                BleRssi: bleRssi,
                PokeOkAt: _pokeOk.TryGetValue(key, out var pokeAt) ? pokeAt : null,
                LastConnectedAt: _lastConnectedAt.TryGetValue(key, out var connAt) ? connAt : null);
            observations.Add(obs);
            obsByKey[key] = obs;
        }

        var policy = new PresencePolicy(
            Enabled: gate.Enabled, Paused: false, AutoUnlock: gate.AutoUnlock,
            AutoLock: gate.AutoLock, RadioAvailable: radio,
            RequireConnectedLink: gate.RequireConnectedLink,
            StrictPairedOnly: gate.StrictPairedOnly,
            UnlockRssiThreshold: gate.UnlockRssiThreshold,
            LockRssiThreshold: gate.LockRssiThreshold,
            FreshEvidenceWindowSec: gate.FreshEvidenceWindowSec,
            LinkGraceSec: gate.LinkGraceSec,
            PokeFreshSec: gate.PokeFreshSec,
            PresentConfirmCount: gate.PresentConfirmCount,
            AbsentConfirmCount: gate.AbsentConfirmCount,
            LockGraceSec: gate.LockGraceSec,
            SignalLossTimeoutSec: gate.SignalLossTimeoutSec,
            AutoLockCooldownSec: gate.AutoLockCooldownSec,
            ReconnectRetryCount: gate.ReconnectRetryCount,
            ReconnectRetryIntervalSec: gate.ReconnectRetryIntervalSec,
            ProbeTimeoutMs: gate.ProbeTimeoutMs,
            DepartureWarningSec: gate.DepartureWarningSec,
            LockCountdownSec: gate.LockCountdownSec);

        var tick = new PresenceTick(policy, observations, IsWorkstationLocked,
            _isAuthority && StillPresentNow(auth, now, gate), now);
        PresenceMachineResult result;
        lock (_machineLock)
        {
            result = PresenceStateMachine.Step(tick, _machine);
            _machine = result.Next;
        }
        var prevState = _state;
        _state = result.Next.State;
        if (_state != prevState) _lastStateChangeAt = now;
        // 代理将状态机维护的重连展示状态写入 state.json，客户端只读
        if (_isAuthority &&
            (_agentState.Reconnecting != result.Next.Reconnecting || _agentState.ReconnectAttempts != result.Next.ReconnectAttempts))
        {
            _agentState.Reconnecting = result.Next.Reconnecting;
            _agentState.ReconnectAttempts = result.Next.ReconnectAttempts;
            AgentStateStore.Save(_agentState);
        }
        _activeMac = _state == PresenceState.Present
            ? DeviceKeyExt.AuthMacFormat(result.ActiveKey) : "";
        _activeRssi = result.ActiveRssi;
        bool prevHardLinked = _lastHardLinked;
        _lastHardLinked = observations.Any(o => o.Connected);
        foreach (var dev in auth)
        {
            var key = new string(dev.Mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
            if (!obsByKey.TryGetValue(key, out var obs)) continue;
            // 展示用 RSSI：新策略下仅实测连接时才显示有效信号强度
            dev.LastRssi = gate.RequireConnectedLink && !obs.Connected ? -127 : obs.Rssi;
        }
        // 首次检测到授权设备（一手射频信号更新或实测链路连通）作为「检测 → 识别」分段点
        if (_isAuthority && _lockCycleActive && _stats.Running &&
            (result.Next.LastAnySignalAt > signalBefore || observations.Any(o => o.Connected)))
            _stats.MarkDeviceDetected(Environment.TickCount64);

        if (pairedChanged) DevicesUpdated?.Invoke();
        if (pairingDirty && _isAuthority) AgentStateStore.Save(_agentState);

        if (_state != prevState)
        {
            var msg = _state switch
            {
                // 「可解锁」只在锁屏 / 登录界面生效，桌面侧统一记为「可锁定」
                PresenceState.Present => L.Fmt(tick.WorkstationLocked ? "log_present" : "log_present_lockable", L.Get("app_name")),
                PresenceState.Absent => auth.Count == 0 ? L.Get("log_no_auth") : L.Get("log_absent"),
                _ => L.Get("status_paused")
            };
            if (!(prevState == PresenceState.Unknown && _state == PresenceState.Absent))
            {
                _log.Info(msg);
                PresenceChanged?.Invoke(_state, msg);
            }
        }

        // 同一轮只读取一次 state.json（且仅在文件变化时反序列化），避免统计属性与 UI 分支重复读盘
        var uiState = _isAuthority ? _agentState : AgentStateStore.Load();
        // UI 展示去抖：后台重连尝试超过 1 次后连续 3 秒仍无法连接才显示「正在确认设备连接」，
        // 显示后至少保持 2 秒；去抖只影响文案，不影响在场判定、自动锁屏与解锁放行。
        if (!_isAuthority)
        {
            var sig = DetectionStatsView.Of(uiState.LastDetectionSeconds, uiState.DetectionDurations,
                uiState.DetectionStartUnixMs, uiState.DetectionLiveSeconds);
            if (sig != _lastStatsSignature)
            {
                _lastStatsSignature = sig;
                StatsChanged?.Invoke();
            }
        }
        int bgAttempts = _isAuthority ? result.Next.ReconnectAttempts : uiState.ReconnectAttempts;
        bool rawReconnect = result.Next.Reconnecting && bgAttempts > 1;
        bool showReconnect = _uiDebouncer.Step(rawReconnect, now);
        _uiReconnectAttempts = showReconnect ? Math.Max(_uiReconnectAttempts, bgAttempts) : 0;

        // 离场预警以 SYSTEM 后台代理的权威状态为准：客户端只读 state.json 展示，
        // 避免本地蓝牙观测与代理分叉时界面显示「马上锁屏」而后台实际并未进入锁定倒计时。
        bool prevDepartureWarning = _uiDepartureWarning;
        if (_isAuthority)
        {
            bool agentWarning = result.DepartureWarning && auth.Count > 0;
            if (_agentState.DepartureWarning != agentWarning)
            {
                _agentState.DepartureWarning = agentWarning;
                AgentStateStore.Save(_agentState);
            }
            _uiDepartureWarning = agentWarning;
        }
        else _uiDepartureWarning = uiState.DepartureWarning && auth.Count > 0;
        // 5) 仅 SYSTEM 后台代理执行放行快照写入、锁屏、桌面离场气泡与主动重连
        if (_isAuthority)
        {
            bool warningNow = _uiDepartureWarning && gate.AutoLock && !tick.WorkstationLocked;
            if (warningNow && !_lastDepartureWarning && (now - _lastDepartureNotice).TotalSeconds >= 8)
            {
                _lastDepartureNotice = now;
                _departureNoticeActive = true;
                DepartureNotifier.NotifyDesktop(_cfg.Language, _log);
            }
            else if (!warningNow && _departureNoticeActive && _state == PresenceState.Present)
            {
                // 离场气泡弹出后、真实锁定前的倒计时内设备重新上线：立即补发「设备上线 · 已取消锁定」气泡，
                // 不再加 1 秒抑制（否则 1 秒内恢复会完全丢失取消锁定反馈）
                _departureNoticeActive = false;
                if ((now - _lastDepartureNotice).TotalSeconds <= 15)
                {
                    _lastDepartureNotice = now;
                    DepartureNotifier.NotifyDesktop(_cfg.Language, _log, recovered: true);
                }
            }
            if (!gate.AutoLock || tick.WorkstationLocked || gate.Paused) _departureNoticeActive = false;
            _lastDepartureWarning = warningNow;

            // 「可解锁」与识别耗时原子过程只在锁屏 / 登录界面生效：
            // 解锁进入桌面后即使检测到授权设备，也只写「可锁定」在场快照，不置放行、不计时、不写样本。
            bool lockScreenContext = _sessionLocked && tick.WorkstationLocked;
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var snapshot = new PresenceSnapshot
            {
                Mac = _state == PresenceState.Present ? _activeMac : "",
                Name = "",
                State = _state.ToString(),
                Timestamp = nowUnix,
                AutoSubmit = lockScreenContext && gate.AutoSubmitCredential && gate.AutoUnlock,
                Enabled = gate.Enabled && gate.AutoUnlock && !gate.Paused && radio && lockScreenContext,
                RadioOk = radio,
                Connected = result.Confirmed,
                Reconnecting = result.Next.Reconnecting,
                SignalAt = SignalAtUnix
            };
            // 终点判定：与 CP LoadPresence 放行条件一致；只认「不可解锁 → 可解锁」的边沿，
            // 因此锁屏前已 Present、状态未发生转换的场景也能准确采样。
            bool unlockable = UnlockablePresence.IsReady(
                lockScreenContext, snapshot.State, snapshot.Mac, snapshot.Enabled, snapshot.RadioOk,
                snapshot.Connected, snapshot.SignalAt, nowUnix, gate.RequireConnectedLink);
            if (!lockScreenContext) _lastSnapshotUnlockable = false;
            // 原子过程异常边沿：设备突然下线/不在场、实测链路断开、离场预警起始或放行条件失效，
            // 一律废弃此前累计的起点与分段，从当前时刻重起一次完整原子过程（不写样本）。
            // 自锁屏起设备就一直不在场的等待阶段不触发边沿，保留锁屏起点，避免反复归零。
            bool anomaly = lockScreenContext && DetectionAnomaly.ShouldRestart(
                cycleRelevant: _stats.Running || _lockCycleSampled,
                wasUnlockable: _lastSnapshotUnlockable, unlockable,
                stateWasPresent: prevState == PresenceState.Present,
                stateIsAbsent: _state == PresenceState.Absent,
                hardLinkLost: prevHardLinked && !_lastHardLinked,
                departureWarningStarted: result.DepartureWarning && !prevDepartureWarning);
            if (anomaly)
                RestartDetectionCycle(_lastSnapshotUnlockable && !unlockable
                    ? "设备下线/放行条件失效" : "设备不在场/链路丢失");
            bool justUnlockable = unlockable && !_lastSnapshotUnlockable;
            _lastSnapshotUnlockable = unlockable;
            bool unlockableChanged = _agentState.LockScreenUnlockable != unlockable;
            if (justUnlockable)
            {
                PresenceStore.WriteNow(snapshot);
                // 最后一次置为可解锁的瞬间即原子过程终点；随后提交前的停留时间不记录
                if (lockScreenContext && _lockCycleActive && _stats.Running)
                {
                    long tickNow = Environment.TickCount64;
                    _stats.MarkUnlockableSnapshot(tickNow);
                    _agentState.DetectionLiveSeconds = _stats.LiveSeconds(tickNow);
                    _agentState.LockScreenUnlockable = unlockable;
                    AgentStateStore.Save(_agentState);
                    CompleteDetectionCycle("检测到设备并置为可解锁");
                }
                else if (unlockableChanged)
                {
                    _agentState.LockScreenUnlockable = unlockable;
                    AgentStateStore.Save(_agentState);
                }
            }
            else
            {
                PresenceStore.Write(snapshot);
                if (unlockableChanged)
                {
                    _agentState.LockScreenUnlockable = unlockable;
                    AgentStateStore.Save(_agentState);
                }
            }
            if (result.ShouldLock)
            {
                _log.Info("手机已离开，自动锁屏");
                SessionLocker.LockWorkstation(_log);
            }
            bool needPoke = result.Next.Reconnecting || _state != PresenceState.Present || !_lastHardLinked;
            int pokeGap = result.Next.Reconnecting ? Math.Max(1, gate.ReconnectRetryIntervalSec) : Math.Max(2, _cfg.ReconnectIntervalSec);
            if (gate.PanWatchdog && needPoke && (now - _lastReconnect).TotalSeconds >= pokeGap)
            {
                _lastReconnect = now;
                foreach (var o in observations)
                {
                    if (!_devices.TryGetValue(o.Key, out var info)) continue;
                    _ = PokeDeviceAsync(info.BluetoothAddress, o.Key, result.Next.Reconnecting);
                }
            }
        }
    }

    /// <summary>锁屏前的最后一次实测复核：RequireConnectedLink 下仅接受配对且实测连通（或 5 秒宽限内）的设备。</summary>
    private bool StillPresentNow(List<AuthorizedDevice> auth, DateTime now, GateConfig gate)
    {
        if (!Win32Bluetooth.IsRadioAvailable() || !gate.Enabled || gate.Paused) return false;
        int grace = Math.Max(0, gate.LinkGraceSec);
        if ((now - MachineState.LastAnySignalAt).TotalSeconds > Math.Max(Math.Max(2, gate.FreshEvidenceWindowSec), grace)) return false;
        foreach (var dev in auth)
        {
            if (!AuthorizedDevice.TryNormalize(dev.Mac, out var norm)) continue;
            var key = new string(norm.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
            _devices.TryGetValue(key, out var info);
            bool pairedOk = info?.Paired == true;
            if (gate.RequireConnectedLink)
            {
                if (!pairedOk || info == null || info.BluetoothAddress == 0) continue;
                try
                {
                    var fresh = Win32Bluetooth.RefreshDevice(info.BluetoothAddress);
                    if (fresh?.Connected == true) return true;
                }
                catch { }
                if (_lastConnectedAt.TryGetValue(key, out var connAt) &&
                    connAt <= now && (now - connAt).TotalSeconds < grace &&
                    (now - MachineState.LastAnySignalAt).TotalSeconds < grace)
                    return true;
            }
            else
            {
                if (gate.StrictPairedOnly && !(pairedOk || dev.IsPaired)) continue;
                if (_pokeOk.TryGetValue(key, out var pokeAt) && (now - pokeAt).TotalSeconds <= 8) return true;
                if ((now - _lastConnectedAt.GetValueOrDefault(key)).TotalSeconds < gate.LinkGraceSec) return true;
                if (info != null && info.BluetoothAddress != 0)
                {
                    try
                    {
                        var fresh = Win32Bluetooth.RefreshDevice(info.BluetoothAddress);
                        if (fresh?.Connected == true) return true;
                    }
                    catch { }
                }
                if (_bleSignals.TryGetValue(DeviceKeyExt.AuthMacFormat(key), out var sig) &&
                    (now - sig.Seen).TotalSeconds <= 3.5 && sig.Rssi >= gate.LockRssiThreshold)
                    return true;
            }
        }
        return false;
    }

    /// <summary>异步探测失败：在锁内基于最新状态机累加尝试次数，避免被下一轮轮询覆盖。</summary>
    private void RecordProbeFailure(bool countAttempt)
    {
        if (!countAttempt) return;
        var now = DateTime.Now;
        lock (_machineLock)
            _machine = PresenceStateMachine.RecordReconnectAttempt(_machine, now);
    }

    /// <summary>异步探测成功：在锁内清零重连尝试次数。</summary>
    private void RecordProbeSuccess(string key, DateTime now)
    {
        lock (_machineLock)
            _machine = PresenceStateMachine.ResetReconnectAttempts(_machine);
        _pokeOk[key] = now;
        Interlocked.Exchange(ref _forcePoll, 1);
    }

    /// <summary>仅后台代理调用：对已配对手机做一次 RFCOMM 服务查询以触发重连。</summary>
    private async Task PokeDeviceAsync(ulong address, string key, bool countAttempt)
    {
        if (!Win32Bluetooth.IsRadioAvailable()) return;
        if (Interlocked.CompareExchange(ref _poking, 1, 0) != 0) return;
        try
        {
            var bt = await BluetoothDevice.FromBluetoothAddressAsync(address);
            if (bt == null)
            {
                RecordProbeFailure(countAttempt);
                return;
            }
            var task = bt.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask();
            var done = await Task.WhenAny(task, Task.Delay(Math.Max(600, _cfg.ProbeTimeoutMs)));
            if (done != task)
            {
                RecordProbeFailure(countAttempt);
                return;
            }
            var res = await task;
            bool live = res.Services.Count > 0 || bt.ConnectionStatus == BluetoothConnectionStatus.Connected;
            bool radioEvidence = (DateTime.Now - MachineState.LastAnySignalAt).TotalSeconds <=
                                 Math.Max(2, _cfg.FreshEvidenceWindowSec);
            if (live && radioEvidence)
                RecordProbeSuccess(key, DateTime.Now);
            else
                RecordProbeFailure(countAttempt);
        }
        catch
        {
            RecordProbeFailure(countAttempt);
        }
        finally { Interlocked.Exchange(ref _poking, 0); }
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
