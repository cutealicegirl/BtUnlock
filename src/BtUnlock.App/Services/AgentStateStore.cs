using System.Text.Json;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 后台代理的统计与配对状态（state.json）。代理只写该文件、不写 config.json；
/// 客户端只读该文件用于界面展示，不写回。文件位于受保护数据目录，明文 JSON 不含密码与用户名。
/// </summary>
public sealed class AgentState
{
    public int Version { get; set; } = 1;
    public double LastDetectionSeconds { get; set; } = -1;
    public List<double> DetectionDurations { get; set; } = new();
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

    public static AgentState Load()
    {
        try
        {
            if (!File.Exists(AppConfig.AgentStatePath)) return new AgentState();
            return JsonSerializer.Deserialize<AgentState>(File.ReadAllText(AppConfig.AgentStatePath)) ?? new AgentState();
        }
        catch { return new AgentState(); }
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
                SecureAcl.ProtectFile(AppConfig.AgentStatePath);
            }
            catch { }
        }
    }

    public static void Clear()
    {
        try { if (File.Exists(AppConfig.AgentStatePath)) File.Delete(AppConfig.AgentStatePath); }
        catch { }
    }
}
