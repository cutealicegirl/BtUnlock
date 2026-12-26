using System.Text.Json;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 后台代理的统计与配对状态（state.json）。代理只写该文件、不写 config.json；
/// 客户端只读该文件用于界面展示，不写回。文件位于受保护数据目录，明文 JSON 不含密码与用户名。
/// </summary>
public sealed class AgentState
{
    /// <summary>统计口径版本：6 为锁屏原子过程「首次开始检测 → 最后一次置为可解锁」，不含 CP 复检窗口与提交前停留；仅统计锁屏场景。</summary>
    public int Version { get; set; } = 6;
    public double LastDetectionSeconds { get; set; } = -1;
    public List<double> DetectionDurations { get; set; } = new();
    /// <summary>代理当前进行中检测的 UTC Unix 毫秒起点；0 表示当前无进行中检测。</summary>
    public long DetectionStartUnixMs { get; set; }
    /// <summary>本次原子过程在「最后一次置为可解锁」瞬间的冻结耗时（秒）；0 表示尚未置为可解锁。</summary>
    public double DetectionLiveSeconds { get; set; }
    /// <summary>锁屏界面当前是否处于可解锁状态（仅锁屏有效，进入桌面立即清零）。</summary>
    public bool LockScreenUnlockable { get; set; }
    public Dictionary<string, DevicePairingState> PairingStatus { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>后台代理的重连状态，仅用于客户端界面展示（不参与解锁判定）。</summary>
    public bool Reconnecting { get; set; }
    public int ReconnectAttempts { get; set; }
    /// <summary>后台代理的权威离场预警状态，仅用于客户端界面展示；锁屏仍只由代理执行。</summary>
    public bool DepartureWarning { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class DevicePairingState
{
    public bool IsPaired { get; set; }
    public uint ClassOfDevice { get; set; }
}

public static class AgentStateStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly object SaveLock = new();
    // 读取失败（原子替换瞬间、状态文件被占用）时沿用上次成功值，避免识别耗时闪回「暂无记录」
    private static AgentState? _cache;
    private static string? _cachedRaw;
    private static DateTime _lastRawCheckUtc = DateTime.MinValue;
    private static readonly TimeSpan RawVerifyInterval = TimeSpan.FromMilliseconds(1000);
    private static readonly BtUnlock.Core.ConfigChangeDetector _change = new();

    public static AgentState Load()
    {
        try
        {
            var fi = new FileInfo(AppConfig.AgentStatePath);
            if (!fi.Exists) return _cache ?? new AgentState();
            var now = DateTime.UtcNow;
            long ticks = fi.LastWriteTimeUtc.Ticks;
            long length = fi.Length;
            lock (SaveLock)
            {
                // 1 秒内用时间戳+长度跳过重复读盘，满足「同一轮不重复读取 state.json」；
                // 超过 1 秒必读一次原始文本比对，避免代理在同时间戳+同长度下更新样本时客户端漏读。
                if (_cache != null &&
                    now - _lastRawCheckUtc < RawVerifyInterval &&
                    !_change.ShouldReload(ticks, length))
                    return _cache;
            }
            string raw = File.ReadAllText(AppConfig.AgentStatePath);
            lock (SaveLock)
            {
                _lastRawCheckUtc = now;
                if (_cache != null && raw == _cachedRaw)
                {
                    _change.Mark(ticks, length);
                    return _cache;
                }
            }
            var state = JsonSerializer.Deserialize<AgentState>(raw);
            if (state != null)
            {
                lock (SaveLock)
                {
                    _cache = state;
                    _cachedRaw = raw;
                    _change.Mark(ticks, length);
                }
                return state;
            }
        }
        catch { }
        return _cache ?? new AgentState();
    }

    public static void Save(AgentState state)
    {
        lock (SaveLock)
        {
            try
            {
                state.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Directory.CreateDirectory(AppConfig.DataDir);
                var tmp = AppConfig.AgentStatePath + ".tmp";
                string json = JsonSerializer.Serialize(state, JsonOpts);
                File.WriteAllText(tmp, json);
                File.Move(tmp, AppConfig.AgentStatePath, true);
                // 目录已禁用继承且仅授权 SYSTEM/Administrators，新建文件自动继承同样 ACL；
                // 不在每次高频保存时重写 ACL，避免放大读取竞态窗口或误删统计文件。
                // 保存登录密码前的 SecureAcl.EnsureDataDirectoryLockedDown 会统一核验并修正所有者。
                _cache = state;
                _cachedRaw = json;
                _lastRawCheckUtc = DateTime.UtcNow;
                try
                {
                    var fi = new FileInfo(AppConfig.AgentStatePath);
                    _change.Mark(fi.LastWriteTimeUtc.Ticks, fi.Length);
                }
                catch { _change.Invalidate(); }
            }
            catch { }
        }
    }

    public static void Clear()
    {
        lock (SaveLock) { _cache = null; _cachedRaw = null; _lastRawCheckUtc = DateTime.MinValue; _change.Invalidate(); }
        try { if (File.Exists(AppConfig.AgentStatePath)) File.Delete(AppConfig.AgentStatePath); }
        catch { }
    }
}
