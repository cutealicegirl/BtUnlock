using System.Text.Json;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 后台代理的统计与配对状态（state.json）。代理只写该文件、不写 config.json；
/// 客户端只读该文件用于界面展示，不写回。文件位于受保护数据目录，明文 JSON 不含密码与用户名。
/// </summary>
public sealed class AgentState
{
    /// <summary>统计口径版本：4 起仅统计锁屏场景（开始检测→检测到设备→快照置为可解锁），由后台代理单调时钟权威计时。</summary>
    public int Version { get; set; } = 4;
    public double LastDetectionSeconds { get; set; } = -1;
    public List<double> DetectionDurations { get; set; } = new();
    /// <summary>代理当前进行中检测的 UTC Unix 毫秒起点；0 表示当前无进行中检测。</summary>
    public long DetectionStartUnixMs { get; set; }
    public Dictionary<string, DevicePairingState> PairingStatus { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>后台代理的重连状态，仅用于客户端界面展示（不参与解锁判定）。</summary>
    public bool Reconnecting { get; set; }
    public int ReconnectAttempts { get; set; }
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

    public static AgentState Load()
    {
        try
        {
            if (!File.Exists(AppConfig.AgentStatePath)) return _cache ?? new AgentState();
            var state = JsonSerializer.Deserialize<AgentState>(File.ReadAllText(AppConfig.AgentStatePath));
            if (state != null)
            {
                lock (SaveLock) _cache = state;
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
                File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts));
                File.Move(tmp, AppConfig.AgentStatePath, true);
                // 目录已禁用继承且仅授权 SYSTEM/Administrators，新建文件自动继承同样 ACL；
                // 不在每次高频保存时重写 ACL，避免放大读取竞态窗口或误删统计文件。
                // 保存登录密码前的 SecureAcl.EnsureDataDirectoryLockedDown 会统一核验并修正所有者。
                _cache = state;
            }
            catch { }
        }
    }

    public static void Clear()
    {
        lock (SaveLock) _cache = null;
        try { if (File.Exists(AppConfig.AgentStatePath)) File.Delete(AppConfig.AgentStatePath); }
        catch { }
    }
}
