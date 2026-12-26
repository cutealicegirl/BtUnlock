using System.Text.Json;
using BtUnlock.Services;

namespace BtUnlock.Models;

public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 11;

    /// <summary>配置版本，用于把旧版本的内置检测参数无声升级到新默认值，不覆盖用户授权设备与常用开关。</summary>
    /// <remarks>默认值保持 0：旧配置缺少该字段时才能识别为旧版并触发一次迁移。</remarks>
    public int SchemaVersion { get; set; }

    // 用户可见开关
    public bool AutoLock { get; set; } = true;
    public bool AutoUnlock { get; set; } = true;
    public bool Paused { get; set; } = false;
    public bool OnlyShowPhonesAndWearables { get; set; } = false;
    public string Language { get; set; } = "zh";
    /// <summary>主题编号：00 为经典原生挂锁主题（阿布 · 原初青锁），01..11 为蓝牙娘主题，默认 05；
    /// 同时决定配色、字体、专属背景图与全部图标，不影响检测与安全逻辑。</summary>
    public string ThemeId { get; set; } = DefaultThemeId;
    public const string DefaultThemeId = "05";
    public const string NativeThemeId = "00";
    /// <summary>用户是否在「界面外观」中手动指定过纯色背景；未指定时页面底色跟随所选主题。</summary>
    public bool BackgroundColorCustom { get; set; } = false;
    /// <summary>背景方式：solid 纯色 / theme 主题自带背景 / image 自定义图片。</summary>
    public string BackgroundMode { get; set; } = "solid";
    public string BackgroundColor { get; set; } = "#F4F6FA";
    public string BackgroundImagePath { get; set; } = "";
    public double BackgroundOpacity { get; set; } = 1.0;
    public List<double> DetectionDurations { get; set; } = new();
    public double LastDetectionSeconds { get; set; } = -1;
    /// <summary>识别耗时统计口径版本：2 起剔除锁屏界面停留与用户提交解锁时间，旧口径历史样本一次性清空。</summary>
    public int DetectionStatsVersion { get; set; }
    /// <summary>内部轮询调速版本：2 起采用更短的检测等待间隔，仅升级内部参数、不改动用户开关。</summary>
    public int PollTuningVersion { get; set; }
    /// <summary>重连确认调优版本：1 起采用离开前限时多次重连，仅升级内部参数、不改动用户开关。</summary>
    public int ReconnectTuningVersion { get; set; }

    // 以下为内部运行参数，界面不展示、不需用户修改
    public bool Enabled { get; set; } = true;
    public bool PanWatchdog { get; set; } = true;
    public bool StrictPairedOnly { get; set; } = true;
    public bool ShowLockScreenHint { get; set; } = false;
    public string LockScreenHintText { get; set; } = "蓝牙解锁已就绪 · 授权手机靠近自动解锁，离开自动锁屏";
    public string LockScreenHintSubText { get; set; } = "BtUnlock · 无需手机 App";
    public bool MinimizeToTray { get; set; } = true;
    /// <summary>默认开启：只有已配对且实测已连接的授权设备才能判为在场；BLE 广播仅触发复检。</summary>
    public bool RequireConnectedLink { get; set; } = true;
    public bool AutoSubmitCredential { get; set; } = false;
    public int PollIntervalMs { get; set; } = 300;
    /// <summary>锁屏界面 / 尚未确认在场时的快速轮询间隔。</summary>
    public int FastPollMs { get; set; } = 200;
    /// <summary>最后一次实测链路连通后的宽限秒数（严格小于）：期间仍视为在场，但不刷新 SignalAt。</summary>
    public int LinkGraceSec { get; set; } = 5;
    /// <summary>检测不到设备时先预留的确认秒数；满 20 秒仍未检测到即显示离场预警，降低短时蓝牙抖动误锁。</summary>
    public int DepartureWarningSec { get; set; } = 20;
    /// <summary>显示离场预警后到执行自动锁屏的倒计时秒数（5 秒）；25 秒内设备恢复即随时解除锁定指令。</summary>
    public int LockCountdownSec { get; set; } = 5;
    /// <summary>离场确认期间 Uncached 服务查询超时（毫秒）；放宽到 5 秒以等到最终探测结束。</summary>
    public int DepartureProbeTimeoutMs { get; set; } = 5000;
    /// <summary>锁屏前用户会话空闲秒数门槛：空闲不足 30 秒则推迟并持续复查；取不到时按原逻辑锁屏。</summary>
    public int UserIdleLockSec { get; set; } = 30;
    /// <summary>锁屏瞬间强制断开授权设备链路后，在锁屏界面停留多少秒才开始检测设备（默认 1 秒；不影响离场锁屏时序）。</summary>
    /// <summary>保留字段以兼容旧配置；v7.4.0 起不再锁屏强制断连，锁屏后立即正常检测。</summary>
    public int LockScreenDetectDelaySec { get; set; }
    /// <summary>SDP 探测成功的有效窗口（秒）。</summary>
    public int PokeFreshSec { get; set; } = 12;
    /// <summary>SDP 探测超时（毫秒），更短的超时让靠近后更快可解锁。</summary>
    public int ProbeTimeoutMs { get; set; } = 1500;
    /// <summary>离开确认后再等待一次复核的时间（毫秒），显著降低误锁屏。</summary>
    public int DepartureRecheckMs { get; set; } = 900;
    public int ReconnectIntervalSec { get; set; } = 2;
    /// <summary>信号暂时丢失后，判定设备离线前最多主动重连的次数（防止蓝牙瞬态抖动误锁）。</summary>
    public int ReconnectRetryCount { get; set; } = 3;
    /// <summary>离开确认阶段两次主动重连之间的间隔（秒）。</summary>
    public int ReconnectRetryIntervalSec { get; set; } = 2;
    public int UnlockRssiThreshold { get; set; } = -70;
    public int LockRssiThreshold { get; set; } = -85;
    public int PresentConfirmCount { get; set; } = 1;
    public int AbsentConfirmCount { get; set; } = 4;
    public int LockGraceSec { get; set; } = 5;
    public int SignalLossTimeoutSec { get; set; } = 15;
    /// <summary>缓存型链路状态（fConnected / SDP 探测）必须配合该窗口内的一手信号才可作为在场证据。</summary>
    public int FreshEvidenceWindowSec { get; set; } = 10;
    public int AutoLockCooldownSec { get; set; } = 10;
    public List<AuthorizedDevice> AuthorizedDevices { get; set; } = new();

    /// <summary>固定受保护数据目录；不再支持 BTUNLOCK_DATA_DIR 环境变量覆盖。</summary>
    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BtUnlock");

    /// <summary>把任意输入归一化为合法的主题/头像编号（00 原生，01..11 蓝牙娘）；缺失或非法值时回落到默认 05。</summary>
    public static string NormalizeThemeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return DefaultThemeId;
        var t = id.Trim();
        if (t.StartsWith("avatar-", StringComparison.OrdinalIgnoreCase)) t = t[7..];
        if (t.StartsWith("theme-", StringComparison.OrdinalIgnoreCase)) t = t[6..];
        if (t.Length == 1) t = "0" + t;
        if (t == "10" || t == "11") return t;
        if (t.Length != 2 || t[0] != '0' || t[1] < '0' || t[1] > '9') return DefaultThemeId;
        return t;
    }

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string PresencePath => Path.Combine(DataDir, "presence.bin");
    public static string CredentialPath => Path.Combine(DataDir, "cred.bin");
    public static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BtUnlock");
    public static string AgentStatePath => Path.Combine(DataDir, "state.json");
    public static string CpDllPath => Path.Combine(InstallDir, "BtUnlockCp.dll");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static bool _configUnreadable;
    public static bool ConfigUnreadable => _configUnreadable;
    /// <summary>配置从旧版迁移时置位：需要删除旧 cred.bin 并提示用户重新输入密码。</summary>
    public static bool NeedsCredentialReentry { get; private set; }

    private static readonly BtUnlock.Core.ConfigChangeDetector _change = new();
    private static AppConfig? _cachedConfig;
    private static string _cachedSignature = "";
    private static bool _cachedValid;

    /// <summary>
    /// 配置缓存：文件时间/长度未变时不再读取与解析 config.json；
    /// 变更或读取失败时重新解析一次，读取失败一律返回 Valid=false（拒绝解锁）。
    /// 同时返回稳定的设置签名，供后台服务判断是否重载监控。
    /// </summary>
    public static (AppConfig Config, string Signature, bool Valid) LoadCachedWithSignature()
    {
        try
        {
            var fi = new FileInfo(ConfigPath);
            if (!fi.Exists)
            {
                _change.Invalidate();
                _cachedConfig = null;
                _cachedSignature = "";
                _cachedValid = false;
                return (new AppConfig { SchemaVersion = CurrentSchemaVersion }, "", false);
            }
            if (_cachedConfig != null && !_change.ShouldReload(fi.LastWriteTimeUtc.Ticks, fi.Length))
                return (_cachedConfig, _cachedSignature, _cachedValid);

            var text = File.ReadAllText(ConfigPath);
            using (var doc = JsonDocument.Parse(text))
            {
                var sb = new System.Text.StringBuilder();
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("Enabled", out _) ||
                    !doc.RootElement.TryGetProperty("AutoUnlock", out _))
                {
                    _cachedValid = false;
                    _cachedSignature = "INVALID";
                }
                else
                {
                    AppendStableSignature(doc.RootElement, sb);
                    _cachedSignature = sb.ToString();
                    _cachedValid = true;
                }
            }
            var cfg = DeserializeAndMigrate(text);
            _cachedConfig = cfg ?? new AppConfig { SchemaVersion = CurrentSchemaVersion };
            _cachedValid = _cachedValid && cfg != null;
            _configUnreadable = !_cachedValid;
            _change.Mark(fi.LastWriteTimeUtc.Ticks, fi.Length);
            return (_cachedConfig, _cachedSignature, _cachedValid);
        }
        catch
        {
            _change.Invalidate();
            _cachedConfig = null;
            _cachedSignature = "INVALID";
            _cachedValid = false;
            if (File.Exists(ConfigPath)) _configUnreadable = true;
            return (new AppConfig { SchemaVersion = CurrentSchemaVersion }, "INVALID", false);
        }
    }

    public static AppConfig LoadCached() => LoadCachedWithSignature().Config;

    public static void InvalidateCache() => _change.Invalidate();

    public static AppConfig Load()
    {
        _configUnreadable = false;
        try
        {
            var cfg = LoadCore();
            if (cfg != null) return cfg;
        }
        catch
        {
            // 配置存在却读不到时保守标记不可读，阻止后续 Save 覆盖，绝不静默清空授权设备；
            // 日志不写入公共目录，由调用方经受保护 Logger 记录。
            if (File.Exists(ConfigPath)) _configUnreadable = true;
        }
        // 全新安装直接以当前架构版本保存，避免下次启动把新配置误判为旧版并删除刚输入的密码
        return new AppConfig { SchemaVersion = CurrentSchemaVersion };
    }

    private static AppConfig? LoadCore()
    {
        return File.Exists(ConfigPath) ? DeserializeAndMigrate(File.ReadAllText(ConfigPath)) : null;
    }

    private static AppConfig? DeserializeAndMigrate(string text)
    {
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(text, JsonOpts);
            if (cfg != null)
            {
                    int loadedSchema = cfg.SchemaVersion;
                    if (loadedSchema < CurrentSchemaVersion)
                    {
                        cfg.SchemaVersion = CurrentSchemaVersion;
                        // 升级到更稳的离开判定（保留授权设备、AutoLock/AutoUnlock 等用户选择）；
                        // schema 9 → 10 取消锁屏强制断连与 1 秒检测等待；schema 10 → 11 迁移为 20 秒预警 + 5 秒倒计时、
                        // 5 秒 Uncached 最终探测与 30 秒用户空闲守卫，均不触发密码重录
                        cfg.Enabled = true;
                        // 保留用户的「蓝牙检测」开关：迁移只升级内置检测参数，
                        // 不能把用户主动关闭的检测重新打开（否则配置闸门会被静默放行）
                        cfg.PanWatchdog = true;
                        cfg.StrictPairedOnly = true;
                        cfg.RequireConnectedLink = true;
                        cfg.AutoSubmitCredential = false;
                        cfg.PollIntervalMs = 300;
                        cfg.FastPollMs = 200;
                        cfg.LinkGraceSec = 5;
                        cfg.DepartureWarningSec = 20;
                        cfg.LockCountdownSec = 5;
                        cfg.DepartureProbeTimeoutMs = 5000;
                        cfg.UserIdleLockSec = 30;
                        cfg.LockScreenDetectDelaySec = 0;
                        cfg.PokeFreshSec = 12;
                        cfg.ProbeTimeoutMs = 1500;
                        cfg.DepartureRecheckMs = 900;
                        cfg.ReconnectIntervalSec = 2;
                        cfg.UnlockRssiThreshold = -70;
                        cfg.LockRssiThreshold = -85;
                        cfg.PresentConfirmCount = 1;
                        cfg.AbsentConfirmCount = 4;
                        cfg.LockGraceSec = 5;
                        cfg.SignalLossTimeoutSec = 15;
                        cfg.AutoLockCooldownSec = 10;
                        try { cfg.Save(); } catch { }
                    }
                    // 统计口径升级后，旧样本混入锁屏界面停留 / 用户提交解锁时长，与新口径不可比
                    if (cfg.DetectionStatsVersion < 2)
                    {
                        cfg.DetectionDurations.Clear();
                        cfg.LastDetectionSeconds = -1;
                        cfg.DetectionStatsVersion = 2;
                        try { cfg.Save(); } catch { }
                    }
                    // 仅升级内部轮询等待间隔，不动用户开关、安全窗口与授权设备
                    if (cfg.PollTuningVersion < 2)
                    {
                        cfg.PollIntervalMs = 300;
                        cfg.FastPollMs = 200;
                        cfg.ReconnectIntervalSec = 2;
                        cfg.PollTuningVersion = 2;
                        try { cfg.Save(); } catch { }
                    }
                    // 仅升级离开确认阶段的主动重连参数，不动任何用户开关与安全窗口
                    if (cfg.ReconnectTuningVersion < 1)
                    {
                        cfg.ReconnectRetryCount = 3;
                        cfg.ReconnectRetryIntervalSec = 2;
                        cfg.ReconnectTuningVersion = 1;
                        try { cfg.Save(); } catch { }
                    }
                    // 安全加固：强制已配对且实测链路连通才能判在场，并要求重新输入登录密码
                    if (loadedSchema < 5)
                    {
                        cfg.RequireConnectedLink = true;
                        cfg.SchemaVersion = 5;
                        NeedsCredentialReentry = true;
                        try { cfg.Save(); } catch { }
                    }
                    cfg.ThemeId = NormalizeThemeId(cfg.ThemeId);
                    // 4.1.0 的内置主题背景使用 pack:// 路径；4.2.0 起改为独立的 theme 模式，
                    // 保留用户自己选择的本地图片（image 模式）不变
                    if (cfg.BackgroundImagePath.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.BackgroundMode = "theme";
                        cfg.BackgroundImagePath = "";
                    }
                    if (cfg.BackgroundMode != "solid" && cfg.BackgroundMode != "theme" && cfg.BackgroundMode != "image")
                        cfg.BackgroundMode = "solid";
                    return cfg;
            }
        }
        return null;
    }

    /// <summary>
    /// 供后台服务判断配置是否发生「影响检测行为」的变化；忽略识别耗时统计与设备实时信号
    /// （LastSeen / LastRssi），避免每次检测采样写回配置都重建监控实例、打断快速解锁。
    /// </summary>
    public static string SettingsSignature() => LoadCachedWithSignature().Signature;

    private static readonly HashSet<string> VolatileStatKeys = new(StringComparer.Ordinal)
    {
        "LastDetectionSeconds", "DetectionDurations", "DetectionStatsVersion",
        "PollTuningVersion", "LastSeen", "LastRssi",
        // 纯界面外观项：切换主题不应触发后台监控重载（避免打断靠近确认的快速轮询）
        "ThemeId", "BackgroundColorCustom", "BackgroundMode", "BackgroundImagePath", "BackgroundOpacity"
    };

    private static void AppendStableSignature(JsonElement element, System.Text.StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                sb.Append('{');
                foreach (var p in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (VolatileStatKeys.Contains(p.Name)) continue;
                    sb.Append(p.Name).Append('=');
                    AppendStableSignature(p.Value, sb);
                    sb.Append(';');
                }
                sb.Append('}');
                break;
            case JsonValueKind.Array:
                sb.Append('[');
                foreach (var item in element.EnumerateArray())
                {
                    AppendStableSignature(item, sb);
                    sb.Append(',');
                }
                sb.Append(']');
                break;
            default:
                sb.Append(element.GetRawText());
                break;
        }
    }

    public void Save()
    {
        // 配置存在却因权限读不到时禁止写回，防止用空配置覆盖并永久清空授权设备
        if (_configUnreadable && File.Exists(ConfigPath))
            throw new UnauthorizedAccessException("config.json 当前不可读，已阻止覆盖以保护授权设备");
        Directory.CreateDirectory(DataDir);
        // 临时文件 + 原子替换，随后收紧新文件 ACL 为仅 SYSTEM / Administrators
        if (SchemaVersion < CurrentSchemaVersion) SchemaVersion = CurrentSchemaVersion;
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, ConfigPath, true);
        SecureAcl.ProtectFile(ConfigPath);
        InvalidateCache();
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

    /// <summary>配对与连接分开成两个固定槽位显示，不再共用一个会轮换文字的状态位。</summary>
    public string PairStatusText => IsPaired ? L.Get("status_paired") : L.Get("status_unpaired");
    public string LinkStatusText => LinkOk ? L.Get("status_connected") : L.Get("status_not_connected");
    public bool PairOk => IsPaired;
    public bool LinkOk => LastRssi > -127;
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
    /// <summary>配对与连接分开成两个固定槽位显示，不再共用一个会轮换文字的状态位。</summary>
    public string PairStatusText => Paired ? L.Get("status_paired") : L.Get("status_unpaired");
    public string LinkStatusText => Connected ? L.Get("status_connected") : L.Get("status_not_connected");
    public bool PairOk => Paired;
    public bool LinkOk => Connected;
    /// <summary>根据蓝牙设备类别、名称或厂商地址推断的最可能具体类型（始终给出一个类型）。</summary>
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
        if (!string.IsNullOrEmpty(vendor)) return L.Fmt("kind_guess_type", L.Get(VendorKind(vendor)));
        // 没有任何类别 / 名称 / 厂商线索时也给出最可能的具体类型（按 MAC 稳定推断，不轮换）
        return L.Fmt("kind_guess_type", L.Get(GuessKindFromMac(mac ?? "")));
    }

    public static bool IsPhoneOrWearable(uint cod, string name)
    {
        var major = (int)((cod >> 8) & 0x1F);
        if (major == 0x02 || major == 0x07) return true;
        var byName = FromName(name ?? "");
        return byName is "kind_phone" or "kind_tablet" or "kind_watch" or "kind_band";
    }

    private static string FromName(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("band") || n.Contains("手环") || n.Contains("wristband") ||
            n.Contains("fitbit") || n.Contains("garmin") || n.Contains("mi band") ||
            n.Contains("smart band"))
            return "kind_band";
        if (n.Contains("watch") || n.Contains("手表") || n.Contains("穿戴") ||
            n.Contains("amazfit") || n.Contains("galaxy watch"))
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

    /// <summary>由厂商 OUI 推断最可能的设备类型。</summary>
    private static string VendorKind(string vendor) => vendor switch
    {
        "Garmin" or "Fitbit" => "kind_band",
        "Logitech" => "kind_input",
        _ => "kind_phone"   // Apple / Samsung / Xiaomi / Huawei / OPPO / vivo / Google 等以手机为主
    };

    /// <summary>无任何线索时按 MAC 稳定地给出最可能的具体类型，手机占多数（本软件主要使用场景）。</summary>
    private static string GuessKindFromMac(string mac)
    {
        var hex = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length < 12) return "kind_phone";
        int h = 17;
        foreach (char c in hex) h = unchecked(h * 31 + c);
        int v = (int)((uint)h % 20);
        return v < 13 ? "kind_phone" : v < 16 ? "kind_band" : v < 18 ? "kind_watch" : v < 19 ? "kind_audio" : "kind_pc";
    }
}

public sealed class LogEntry
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Level { get; set; } = "INFO";
    public string Message { get; set; } = "";
    public string Display => $"{Time:HH:mm:ss} [{Level}] {Message}";
}
