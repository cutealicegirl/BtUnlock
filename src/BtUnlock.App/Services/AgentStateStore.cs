using System.Text;
using System.Text.Json;
using BtUnlock.Core;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 后台代理的统计与配对状态（state.json）。代理只写该文件、不写 config.json；
/// 客户端只读该文件用于界面展示，不写回。文件位于受保护数据目录，明文 JSON 不含密码与用户名。
/// </summary>
public sealed class AgentState : IDetectionCycleState
{
    /// <summary>统计口径版本：7 为「离场 → 检测到重新连接上 → 确认可解锁状态」原子段，均值仅累计完整原子段。</summary>
    public int Version { get; set; } = 7;
    public double LastDetectionSeconds { get; set; } = -1;
    public List<double> DetectionDurations { get; set; } = new();
    /// <summary>代理当前进行中原子段的 UTC Unix 毫秒离场起点；0 表示当前无进行中原子段。</summary>
    public long DetectionStartUnixMs { get; set; }
    /// <summary>当前原子段在「最后一次确认可解锁」瞬间的冻结耗时（秒）；0 表示尚未确认可解锁。</summary>
    public double DetectionLiveSeconds { get; set; }
    /// <summary>锁屏界面当前是否处于可解锁状态（仅锁屏有效，进入桌面立即清零）。</summary>
    public bool LockScreenUnlockable { get; set; }
    /// <summary>最近一次提交解锁进入桌面的本地展示时间点（UTC Unix 毫秒）；0 表示尚无记录。</summary>
    public long LastUnlockUnixMs { get; set; }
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
    private static readonly Logger Log = new();
    // 读取失败（原子替换瞬间、状态文件被占用）时沿用上次成功值，避免识别耗时闪回「暂无记录」
    private static AgentState? _cache;
    private static readonly BtUnlock.Core.ConfigChangeDetector _change = new();

    // 原子替换短暂重试：0 / 15 / 30 / 60 ms，共约 105 ms，不影响锁屏检测时序
    private static readonly int[] ReplaceDelayMs = { 0, 15, 30, 60 };

    /// <summary>允许与原子替换或其他读取者并发，且允许替换瞬间旧文件被删除。</summary>
    private static string ReadAllShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static AgentState Load()
    {
        try
        {
            var fi = new FileInfo(AppConfig.AgentStatePath);
            if (!fi.Exists) return _cache ?? new AgentState();
            long ticks = fi.LastWriteTimeUtc.Ticks;
            long length = fi.Length;
            lock (SaveLock)
            {
                // 时间戳 + 长度未变化则跳过读盘与 JSON 解析；变化时立即重新读取
                if (_cache != null && !_change.ShouldReload(ticks, length))
                    return _cache;
            }
            var state = JsonSerializer.Deserialize<AgentState>(ReadAllShared(AppConfig.AgentStatePath));
            if (state != null)
            {
                lock (SaveLock)
                {
                    _cache = state;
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
                File.WriteAllText(tmp, json, new UTF8Encoding(false));

                Exception? lastError = null;
                bool replaced = false;
                for (int i = 0; i < ReplaceDelayMs.Length; i++)
                {
                    if (ReplaceDelayMs[i] > 0) Thread.Sleep(ReplaceDelayMs[i]);
                    try
                    {
                        File.Move(tmp, AppConfig.AgentStatePath, true);
                        replaced = true;
                        break;
                    }
                    catch (Exception ex) { lastError = ex; }
                }
                if (!replaced)
                {
                    // 替换失败绝不静默丢弃：记录错误日志并清理临时文件，等待下次保存重试
                    Log.Error($"state.json 替换失败（重试 {ReplaceDelayMs.Length} 次），本次统计未落盘：" +
                              $"{lastError?.GetType().Name} {lastError?.Message}");
                    try { File.Delete(tmp); } catch { }
                    return;
                }

                // 目录已禁用继承且仅授权 SYSTEM/Administrators，新建文件自动继承同样 ACL；
                // 不在每次高频保存时重写 ACL，避免放大读取竞态窗口或误删统计文件。
                // 保存登录密码前的 SecureAcl.EnsureDataDirectoryLockedDown 会统一核验并修正所有者。
                _cache = state;
                try
                {
                    var fi = new FileInfo(AppConfig.AgentStatePath);
                    _change.Mark(fi.LastWriteTimeUtc.Ticks, fi.Length);
                }
                catch { _change.Invalidate(); }
            }
            catch (Exception ex)
            {
                Log.Error($"state.json 保存失败，本次统计未落盘：{ex.GetType().Name} {ex.Message}");
            }
        }
    }

    public static void Clear()
    {
        lock (SaveLock) { _cache = null; _change.Invalidate(); }
        try { if (File.Exists(AppConfig.AgentStatePath)) File.Delete(AppConfig.AgentStatePath); }
        catch (Exception ex) { Log.Warn($"state.json 清理失败：{ex.GetType().Name} {ex.Message}"); }
    }
}
