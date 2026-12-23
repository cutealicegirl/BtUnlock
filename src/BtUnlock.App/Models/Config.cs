using System.Text.Json;
using BtUnlock.Services;

namespace BtUnlock.Models;

public sealed class AppConfig
{
    public bool Enabled { get; set; } = true;
    public bool AutoLock { get; set; } = true;
    public bool AutoUnlock { get; set; } = true;
    public bool PanWatchdog { get; set; } = true;
    /// <summary>严格模式：只认 Windows 已配对且实际建立链路的设备，忽略 BLE/经典蓝牙广播信号。</summary>
    public bool StrictPairedOnly { get; set; } = true;
    public bool ShowLockScreenHint { get; set; } = false;
    public string LockScreenHintText { get; set; } = "蓝牙解锁已就绪 · 授权手机靠近自动解锁，离开自动锁屏";
    public string LockScreenHintSubText { get; set; } = "BtUnlock · 无需手机 App";
    public bool StartWithWindows { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoSubmitCredential { get; set; } = false;
    public int PollIntervalMs { get; set; } = 2000;
    public int ReconnectIntervalSec { get; set; } = 15;
    public int UnlockRssiThreshold { get; set; } = -75;
    public int LockRssiThreshold { get; set; } = -85;
    public int PresentConfirmCount { get; set; } = 2;
    public int AbsentConfirmCount { get; set; } = 3;
    public int LockGraceSec { get; set; } = 4;
    public int SignalLossTimeoutSec { get; set; } = 12;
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
                if (cfg != null) return cfg;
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
