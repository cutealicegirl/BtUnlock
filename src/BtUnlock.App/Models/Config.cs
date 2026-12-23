using System.Text.Json;
using BtUnlock.Services;

namespace BtUnlock.Models;

public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 3;

    /// <summary>配置版本，用于把旧版本的内置检测参数无声升级到新默认值，不覆盖用户授权设备与常用开关。</summary>
    /// <remarks>默认值保持 0：旧配置缺少该字段时才能识别为旧版并触发一次迁移。</remarks>
    public int SchemaVersion { get; set; }

    // 用户可见开关
    public bool AutoLock { get; set; } = true;
    public bool AutoUnlock { get; set; } = true;
    public bool Paused { get; set; } = false;
    public bool OnlyShowPhonesAndWearables { get; set; } = false;
    public string Language { get; set; } = "zh";
    public string BackgroundMode { get; set; } = "solid";
    public string BackgroundColor { get; set; } = "#F4F6FA";
    public string BackgroundImagePath { get; set; } = "";
    public double BackgroundOpacity { get; set; } = 1.0;
    public List<double> DetectionDurations { get; set; } = new();
    public double LastDetectionSeconds { get; set; } = -1;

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

    public static string DataDir => Environment.GetEnvironmentVariable("BTUNLOCK_DATA_DIR") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BtUnlock");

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
                    else if (cfg.SchemaVersion < CurrentSchemaVersion)
                    {
                        // 2 -> 3：仅升级配置版本，保留用户已有授权设备、开关与界面设置
                        cfg.SchemaVersion = CurrentSchemaVersion;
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
        // 临时文件 + 原子替换：即使旧 config.json 被 SYSTEM 收紧过 ACL，
        // 普通权限客户端仍可凭目录写权限完成保存，随后再补齐交互用户 ACL
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, ConfigPath, true);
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
    public uint ClassOfDevice { get; set; }

    public string StatusText => LastRssi > -127 ? L.Get("status_connected")
        : (IsPaired ? L.Get("status_paired") : L.Get("status_nearby"));
    public string TypeText => BluetoothDeviceKind.Describe(ClassOfDevice, Name, Mac);
    public string RevokeText => L.Get("btn_revoke");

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
    public string StatusText => Connected ? L.Get("status_connected")
        : (Paired ? L.Get("status_paired") : L.Get("status_nearby"));
    /// <summary>根据蓝牙设备类别、名称或厂商地址推断的可能类型，供列表展示。</summary>
    public string TypeText => BluetoothDeviceKind.Describe(ClassOfDevice, Name, Mac);
    /// <summary>是否疑似手机或穿戴设备，供「只显示手机和穿戴设备」筛选使用。</summary>
    public bool IsPhoneOrWearable => BluetoothDeviceKind.IsPhoneOrWearable(ClassOfDevice, Name);
    public string GrantText => L.Get("btn_grant");
    /// <summary>固定槽位显示授权状态，避免扫描刷新时布局跳动。</summary>
    public string AuthMarkText { get; set; } = "";
    // 这两个画刷只供设置窗口的列表绑定使用；后台监控服务不引用 WPF 程序集，编译时排除以保持轻量
#if BTUNLOCK_APP
    public System.Windows.Media.Brush AuthBadgeBg { get; set; } = System.Windows.Media.Brushes.Transparent;
    public System.Windows.Media.Brush AuthMarkFg { get; set; } = System.Windows.Media.Brushes.SlateGray;
#endif
    public bool CanGrant { get; set; } = true;
}

/// <summary>根据蓝牙 Class of Device、设备名称与 OUI 推断设备类型（不依赖任何外部数据库）。</summary>
public static class BluetoothDeviceKind
{
    public static string Describe(uint cod, string name, string mac)
    {
        var major = (int)((cod >> 8) & 0x1F);
        switch (major)
        {
            case 0x01: return L.Get("kind_pc");
            case 0x02: return L.Get("kind_phone");
            case 0x03: return L.Get("kind_network");
            case 0x04: return L.Get("kind_audio");
            case 0x05: return L.Get("kind_input");
            case 0x06: return L.Get("kind_camera");
            case 0x07: return L.Get("kind_watch");
        }
        var byName = FromName(name ?? "");
        if (!string.IsNullOrEmpty(byName)) return L.Get(byName);
        var vendor = FromOui(mac ?? "");
        if (!string.IsNullOrEmpty(vendor)) return L.Fmt("kind_guess", vendor);
        return L.Get("kind_generic");
    }

    public static bool IsPhoneOrWearable(uint cod, string name)
    {
        var major = (int)((cod >> 8) & 0x1F);
        if (major == 0x02 || major == 0x07) return true;
        var byName = FromName(name ?? "");
        return byName == "kind_phone" || byName == "kind_tablet" || byName == "kind_watch";
    }

    private static string FromName(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("watch") || n.Contains("手环") || n.Contains("手表") || n.Contains("穿戴") ||
            n.Contains("fitbit") || n.Contains("garmin") || n.Contains("amazfit") || n.Contains("wristband"))
            return "kind_watch";
        if (n.Contains("ipad") || n.Contains("tablet") || n.Contains("平板"))
            return "kind_tablet";
        if (n.Contains("iphone") || n.Contains("redmi") || n.Contains("huawei") || n.Contains("mate") ||
            n.Contains("poco") || n.Contains("oneplus") || n.Contains("samsung") || n.Contains("galaxy") ||
            n.Contains("pixel") || n.Contains("xiaomi") || n.Contains("oppo") || n.Contains("vivo") ||
            n.Contains("honor") || n.Contains("realme") || n.Contains("nokia") || n.Contains("手机") ||
            n.Contains("phone") || n.Contains("android"))
            return "kind_phone";
        if (n.Contains("airpods") || n.Contains("buds") || n.Contains("headphone") || n.Contains("headset") ||
            n.Contains("earphone") || n.Contains("earbuds") || n.Contains("speaker") || n.Contains("jbl") ||
            n.Contains("bose") || n.Contains("耳机") || n.Contains("音箱"))
            return "kind_audio";
        if (n.Contains("laptop") || n.Contains("notebook") || n.Contains("surface") || n.Contains("thinkpad") ||
            n.Contains("电脑") || n.Contains("笔记本"))
            return "kind_pc";
        if (n.Contains("keyboard") || n.Contains("mouse") || n.Contains("logitech") ||
            n.Contains("键盘") || n.Contains("鼠标"))
            return "kind_input";
        return "";
    }

    private static string FromOui(string mac)
    {
        var hex = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length < 6) return "";
        var oui = hex[..6];
        return oui switch
        {
            "F0D179" or "F4F5D8" or "3C22FB" or "A4C361" or "D0A037" or "70DEA0" or "B4D35B" => "Apple",
            "001A8A" or "004C3F" or "0C3E9F" or "94DB2E" or "E4E0F8" or "5CF8DF" => "Samsung",
            "64B420" or "A086C8" or "CC8E71" or "509B9D" or "F8A45C" or "BC9A6C" => "Xiaomi / Redmi",
            "001E10" or "ACFA6B" or "E468A4" or "C85018" or "F4EC1C" => "Huawei",
            "101D6E" or "54E153" or "A8B652" or "CC1DDB" => "OPPO / OnePlus",
            "0C1B45" or "B4595E" or "D4F4C8" => "vivo",
            "3C5A37" or "94E96B" or "B0E1E5" => "Google",
            "001B10" or "D8B30C" or "0030D1" => "Garmin",
            "001DF6" or "FC4882" => "Fitbit",
            "0010AE" or "0014AB" or "0030DB" => "Logitech",
            _ => ""
        };
    }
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
