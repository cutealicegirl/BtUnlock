using System.Text.Json;
using BtUnlock.Services;

namespace BtUnlock.Models;

public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 2;

    /// <summary>配置版本，用于把旧版本的内置检测参数无声升级到新默认值，不覆盖用户授权设备与常用开关。</summary>
    /// <remarks>默认值保持 0：旧配置缺少该字段时才能识别为旧版并触发一次迁移。</remarks>
    public int SchemaVersion { get; set; }

    // 用户可见开关
    public bool AutoLock { get; set; } = true;
    public bool AutoUnlock { get; set; } = true;
    public bool Paused { get; set; } = false;

    // 以下为内部运行参数，界面不展示、不需用户修改
    public bool Enabled { get; set; } = true;
    public bool PanWatchdog { get; set; } = true;
    public bool StrictPairedOnly { get; set; } = true;
    public bool ShowLockScreenHint { get; set; } = false;
    public string LockScreenHintText { get; set; } = "蓝牙解锁已就绪 · 授权手机靠近自动解锁，离开自动锁屏";
    public string LockScreenHintSubText { get; set; } = "BtUnlock · 无需手机 App";
    public bool StartWithWindows { get; set; } = false;
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoSubmitCredential { get; set; } = false;
    public int PollIntervalMs { get; set; } = 1000;
    public int ReconnectIntervalSec { get; set; } = 6;
    public int UnlockRssiThreshold { get; set; } = -70;
    public int LockRssiThreshold { get; set; } = -85;
    public int PresentConfirmCount { get; set; } = 1;
    public int AbsentConfirmCount { get; set; } = 3;
    public int LockGraceSec { get; set; } = 5;
    public int SignalLossTimeoutSec { get; set; } = 15;
    public int AutoLockCooldownSec { get; set; } = 10;
    public List<AuthorizedDevice> AuthorizedDevices { get; set; } = new();

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BtUnlock");

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string PresencePath => Path.Combine(DataDir, "presence.bin");
    public static string CredentialPath => Path.Combine(DataDir, "cred.bin");
    public static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BtUnlock");
    public static string CpDllPath => Path.Combine(InstallDir, "BtUnlockCp.dll");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), JsonOpts);
                if (cfg != null)
                {
                    if (cfg.SchemaVersion < CurrentSchemaVersion)
                    {
                        cfg.SchemaVersion = CurrentSchemaVersion;
                        // 升级到更快的靠近响应与更稳的离开判定（保留授权设备、AutoLock/AutoUnlock 等用户选择）
                        cfg.Enabled = true;
                        cfg.Paused = false;
                        cfg.PanWatchdog = true;
                        cfg.StrictPairedOnly = true;
                        cfg.StartWithWindows = false;
                        cfg.AutoSubmitCredential = false;
                        cfg.PollIntervalMs = 1000;
                        cfg.ReconnectIntervalSec = 6;
                        cfg.UnlockRssiThreshold = -70;
                        cfg.LockRssiThreshold = -85;
                        cfg.PresentConfirmCount = 1;
                        cfg.AbsentConfirmCount = 3;
                        cfg.LockGraceSec = 5;
                        cfg.SignalLossTimeoutSec = 15;
                        try { cfg.Save(); } catch { }
                    }
                    return cfg;
                }
            }
        }
        catch { }
        return new AppConfig();
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, JsonOpts));
        SecureAcl.ProtectFile(ConfigPath);
    }
}

public sealed class AuthorizedDevice
{
    public string Mac { get; set; } = "";   // 格式 AA:BB:CC:DD:EE:FF
    public string Name { get; set; } = "";
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public int LastRssi { get; set; } = -127;
    public DateTime LastSeen { get; set; } = DateTime.MinValue;
    public bool IsPaired { get; set; }

    public string StatusText => LastRssi > -127 ? "在附近" : (IsPaired ? "已配对" : "等待配对");

    public string NormalizedMac => Mac.Replace(":", "").Replace("-", "").ToUpperInvariant();

    public static bool TryNormalize(string input, out string normalized)
    {
        normalized = "";
        var s = new string(input.Where(c => char.IsAsciiHexDigit(c)).ToArray()).ToUpperInvariant();
        if (s.Length != 12) return false;
        normalized = string.Join(":", Enumerable.Range(0, 6).Select(i => s.Substring(i * 2, 2)));
        return true;
    }
}

public sealed class DiscoveredDevice
{
    public string Mac { get; set; } = "";
    public string Name { get; set; } = "";
    public int Rssi { get; set; } = -127;
    public bool Paired { get; set; }
    public bool Connected { get; set; }
    public string Source { get; set; } = ""; // 配对 / 广播 / 查询
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public DateTime InquirySeen { get; set; } = DateTime.MinValue; // 仅经典蓝牙查询实际扫到时更新
    public uint ClassOfDevice { get; set; }
    public ulong BluetoothAddress { get; set; }
    public string StatusText => Connected ? "已连接" : (Paired ? "已配对" : "附近设备");
}

public sealed class LogEntry
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Level { get; set; } = "INFO";
    public string Message { get; set; } = "";
    public string Display => $"{Time:HH:mm:ss} [{Level}] {Message}";
}

public enum PresenceState
{
    Unknown,
    Absent,
    Present
}
