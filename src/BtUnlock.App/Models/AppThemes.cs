using BtUnlock.Services;

namespace BtUnlock.Models;

/// <summary>一个全局主题：00 为经典原生挂锁主题（阿布），01..11 为「蓝牙娘」主题，编号与对应头像一致。
/// 包含角色名字、配色、字体、专属背景图与界面表面色；
/// DayInk / NightTint 为图片背景模式下的主题染色深墨与暗底，避免使用生硬纯黑。
/// 语义状态色（成功 / 配对 / 授权 / 警告 / 错误 / 信息）与四色图标保持固定含义，不随主题改写。</summary>
public sealed record AppTheme(
    string Id,
    string Accent,
    string AccentDark,
    string AccentSoft,
    string AccentText,
    string Bg,
    string Card,
    string Border,
    string TextMain,
    string TextSub,
    string SidebarBg,
    string SideChipBg,
    string NavHoverBg,
    string ChipBg,
    string RowBg,
    string InputBg,
    string TrackOff,
    string SideText,
    string SideTextSub,
    string SideTipAccent,
    string SideTipSub,
    string SecondaryBg,
    string SecondaryFg,
    string SecondaryHover,
    string FontStack,
    string CharacterKey,
    string DayInk,
    string NightTint);

/// <summary>12 套全局主题（00 原生 + 01..11 蓝牙娘，与头像/背景一一对应，默认 05 霓可）。
/// 每位角色的名字见 CharacterKey（对应多语言 theme_char_XX）。</summary>
public static class AppThemes
{
    public const string NativeId = AppConfig.NativeThemeId;
    public const string DefaultId = AppConfig.DefaultThemeId;

    public static readonly AppTheme[] All =
    {
        // 00 原生：经典绿色挂锁 + 白色蓝牙符文，清爽科技配色，无娘化形象与专属背景
        new("00",
            Accent: "#10B981", AccentDark: "#059669", AccentSoft: "#E7F8F1", AccentText: "#047857",
            Bg: "#F4F6FA", Card: "#FFFFFF", Border: "#E5EAF2", TextMain: "#111827", TextSub: "#64748B",
            SidebarBg: "#FFFFFF", SideChipBg: "#EFF8F3", NavHoverBg: "#EAF5EF", ChipBg: "#F1F5F9",
            RowBg: "#F8FAFC", InputBg: "#FFFFFF", TrackOff: "#D1D9E4",
            SideText: "#334155", SideTextSub: "#94A3B8", SideTipAccent: "#059669", SideTipSub: "#64748B",
            SecondaryBg: "#EEF7F3", SecondaryFg: "#334155", SecondaryHover: "#E3F1EB",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_00", DayInk: "#14251F", NightTint: "#10241D"),

        // 01 薄荷清风 · 露米：清爽薄荷绿 + 白底，与 01 薄荷双马尾呼应
        new("01",
            Accent: "#10B981", AccentDark: "#059669", AccentSoft: "#E7F8F1", AccentText: "#047857",
            Bg: "#F4FAF7", Card: "#FFFFFF", Border: "#E1F0E9", TextMain: "#12211C", TextSub: "#5F746C",
            SidebarBg: "#FFFFFF", SideChipBg: "#EFF8F3", NavHoverBg: "#EAF5EF", ChipBg: "#EFF7F3",
            RowBg: "#F7FCFA", InputBg: "#FFFFFF", TrackOff: "#CFE3DA",
            SideText: "#2C443C", SideTextSub: "#8FA8A0", SideTipAccent: "#059669", SideTipSub: "#5C7A71",
            SecondaryBg: "#EEF7F3", SecondaryFg: "#2C443C", SecondaryHover: "#E3F1EB",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_01", DayInk: "#142B24", NightTint: "#102820"),

        // 02 樱花微甜：樱粉主色 + 粉白底，与 02 樱花波波头呼应
        new("02",
            Accent: "#E8749F", AccentDark: "#CE5585", AccentSoft: "#FDECF3", AccentText: "#B63C6B",
            Bg: "#FDF6F8", Card: "#FFFFFF", Border: "#F6E1E9", TextMain: "#2A1B22", TextSub: "#7A6470",
            SidebarBg: "#FFFFFF", SideChipBg: "#FCEEF3", NavHoverBg: "#FBEEF3", ChipBg: "#FCEFF4",
            RowBg: "#FEF8FA", InputBg: "#FFFFFF", TrackOff: "#F0D6E0",
            SideText: "#4A2E3A", SideTextSub: "#B497A4", SideTipAccent: "#D14E7C", SideTipSub: "#85636F",
            SecondaryBg: "#FBEFF3", SecondaryFg: "#4A2E3A", SecondaryHover: "#F7E3EA",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_02", DayInk: "#33202A", NightTint: "#2C1622"),

        // 03 冰蓝极光：冰蓝主色 + 冷调浅底，与 03 冰蓝长发耳机呼应
        new("03",
            Accent: "#1E9BE0", AccentDark: "#0C7FBF", AccentSoft: "#E4F4FD", AccentText: "#0B6FA4",
            Bg: "#F3F9FE", Card: "#FFFFFF", Border: "#DCECF8", TextMain: "#10222E", TextSub: "#5B7486",
            SidebarBg: "#FFFFFF", SideChipBg: "#E9F5FD", NavHoverBg: "#E8F4FC", ChipBg: "#EAF5FC",
            RowBg: "#F6FBFE", InputBg: "#FFFFFF", TrackOff: "#C9DDEB",
            SideText: "#274355", SideTextSub: "#8FA9BC", SideTipAccent: "#0C7FBF", SideTipSub: "#5E7B8D",
            SecondaryBg: "#E9F4FB", SecondaryFg: "#274355", SecondaryHover: "#DCEBF7",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_03", DayInk: "#172B3A", NightTint: "#12283A"),

        // 04 蜜糖元气：蜜金主色 + 奶油底，与 04 金发丸子头呼应
        new("04",
            Accent: "#E8912A", AccentDark: "#C9761A", AccentSoft: "#FEF2E0", AccentText: "#A65B0E",
            Bg: "#FFF9F0", Card: "#FFFFFF", Border: "#F4E6D0", TextMain: "#2B2113", TextSub: "#7C6A52",
            SidebarBg: "#FFFFFF", SideChipBg: "#FDF3E3", NavHoverBg: "#FCF2E2", ChipBg: "#FCF3E4",
            RowBg: "#FFFBF4", InputBg: "#FFFFFF", TrackOff: "#EBDCC4",
            SideText: "#4C3A22", SideTextSub: "#B09C82", SideTipAccent: "#C9761A", SideTipSub: "#856E52",
            SecondaryBg: "#FBF2E2", SecondaryFg: "#4C3A22", SecondaryHover: "#F6E8CF",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_04", DayInk: "#332715", NightTint: "#2E2213"),

        // 05 夜紫霓虹（默认）：夜紫主色 + 淡紫底，与 05 夜紫猫耳 + 霓虹绿锁呼应
        new("05",
            Accent: "#6E4BF0", AccentDark: "#5A38D6", AccentSoft: "#ECE8FE", AccentText: "#5A38D6",
            Bg: "#F7F5FF", Card: "#FFFFFF", Border: "#E4DEF8", TextMain: "#1C1630", TextSub: "#6C6488",
            SidebarBg: "#FFFFFF", SideChipBg: "#F0ECFD", NavHoverBg: "#EFEBFD", ChipBg: "#F1EDFD",
            RowBg: "#FAF8FF", InputBg: "#FFFFFF", TrackOff: "#D6CEEE",
            SideText: "#322A52", SideTextSub: "#9A93B8", SideTipAccent: "#5A38D6", SideTipSub: "#6F6790",
            SecondaryBg: "#F0ECFC", SecondaryFg: "#322A52", SecondaryHover: "#E6E0F9",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_05", DayInk: "#241B3E", NightTint: "#1F163B"),

        // 06 墨玉和风：墨绿主色 + 宣纸米底 + 楷体，与 06 黑发双髻和风呼应
        new("06",
            Accent: "#2F9E7A", AccentDark: "#1F7D5F", AccentSoft: "#E5F4EE", AccentText: "#1B6A51",
            Bg: "#F7F5EE", Card: "#FFFDF7", Border: "#E7E1D2", TextMain: "#1F2A26", TextSub: "#6F766C",
            SidebarBg: "#FFFDF8", SideChipBg: "#F1EDE0", NavHoverBg: "#EFEBDD", ChipBg: "#F2EFE4",
            RowBg: "#FBF9F2", InputBg: "#FFFFFF", TrackOff: "#D8D2C0",
            SideText: "#333F39", SideTextSub: "#9A9A88", SideTipAccent: "#1F7D5F", SideTipSub: "#6F766C",
            SecondaryBg: "#F2EEE2", SecondaryFg: "#333F39", SecondaryHover: "#E9E4D4",
            FontStack: "KaiTi, Microsoft YaHei UI", CharacterKey: "theme_char_06", DayInk: "#1F2E27", NightTint: "#1A2B24"),

        // 07 奶白软萌：软薄荷主色 + 奶白底 + 幼圆，与 07 Q版芽芽呼应
        new("07",
            Accent: "#35B794", AccentDark: "#229B79", AccentSoft: "#E6F8F2", AccentText: "#1C7A60",
            Bg: "#FFFBF4", Card: "#FFFFFF", Border: "#F0E7D8", TextMain: "#2B2721", TextSub: "#7D7568",
            SidebarBg: "#FFFEFB", SideChipBg: "#FBF4E6", NavHoverBg: "#FAF4E8", ChipBg: "#FAF5EA",
            RowBg: "#FFFCF6", InputBg: "#FFFFFF", TrackOff: "#E7DFCE",
            SideText: "#4A4136", SideTextSub: "#B2A895", SideTipAccent: "#229B79", SideTipSub: "#857A69",
            SecondaryBg: "#FAF4E8", SecondaryFg: "#4A4136", SecondaryHover: "#F4EBD9",
            FontStack: "YouYuan, Microsoft YaHei UI", CharacterKey: "theme_char_07", DayInk: "#312A1E", NightTint: "#282319"),

        // 08 森野精灵：森林草绿主色 + 淡青底，与 08 森系精灵花环呼应
        new("08",
            Accent: "#5A9E5F", AccentDark: "#3F7F45", AccentSoft: "#E8F3E4", AccentText: "#2F6A36",
            Bg: "#F5F9F2", Card: "#FFFFFF", Border: "#DEEBD8", TextMain: "#1B261B", TextSub: "#64735F",
            SidebarBg: "#FFFFFF", SideChipBg: "#EDF5E9", NavHoverBg: "#ECF4E7", ChipBg: "#EEF5EA",
            RowBg: "#F8FBF6", InputBg: "#FFFFFF", TrackOff: "#CDDFC7",
            SideText: "#33452F", SideTextSub: "#97A892", SideTipAccent: "#3F7F45", SideTipSub: "#65785F",
            SecondaryBg: "#EDF4E8", SecondaryFg: "#33452F", SecondaryHover: "#E1EDDA",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_08", DayInk: "#1E2C20", NightTint: "#1A2A1D"),

        // 09 马卡龙糖：草莓粉主色 + 奶油底 + 幼圆，与 09 马卡龙双包呼应
        new("09",
            Accent: "#F08093", AccentDark: "#DA6079", AccentSoft: "#FDEBF0", AccentText: "#BA4464",
            Bg: "#FFF8F5", Card: "#FFFFFF", Border: "#F7E3E0", TextMain: "#2E2124", TextSub: "#826B6F",
            SidebarBg: "#FFFFFF", SideChipBg: "#FDF0EE", NavHoverBg: "#FCEEEC", ChipBg: "#FDF1F0",
            RowBg: "#FFFBF9", InputBg: "#FFFFFF", TrackOff: "#EFD8D8",
            SideText: "#4C3538", SideTextSub: "#B89DA0", SideTipAccent: "#DB5773", SideTipSub: "#8A6F72",
            SecondaryBg: "#FCEFF0", SecondaryFg: "#4C3538", SecondaryHover: "#F7E2E4",
            FontStack: "YouYuan, Microsoft YaHei UI", CharacterKey: "theme_char_09", DayInk: "#36212A", NightTint: "#2E1923"),

        // 10 星蓝学院：藏蓝主色 + 冷白底 + 等线，与 10 深蓝麻花辫学院服呼应
        new("10",
            Accent: "#1F5FA8", AccentDark: "#174C8A", AccentSoft: "#E6EFF9", AccentText: "#164880",
            Bg: "#F3F6FB", Card: "#FFFFFF", Border: "#DCE5F0", TextMain: "#131E2E", TextSub: "#5F6F85",
            SidebarBg: "#FFFFFF", SideChipBg: "#EAF0F8", NavHoverBg: "#EAF1F9", ChipBg: "#ECF2F9",
            RowBg: "#F7FAFD", InputBg: "#FFFFFF", TrackOff: "#C9D6E6",
            SideText: "#2A3A50", SideTextSub: "#90A0B5", SideTipAccent: "#174C8A", SideTipSub: "#61728A",
            SecondaryBg: "#EAF0F8", SecondaryFg: "#2A3A50", SecondaryHover: "#DFE8F3",
            FontStack: "DengXian, Microsoft YaHei UI", CharacterKey: "theme_char_10", DayInk: "#182940", NightTint: "#13233A"),

        // 11 珊瑚夏风 · 璃夏：珊瑚橘 + 海盐蓝，与 11 海风贝壳双色挑染、海边霓虹呼应
        new("11",
            Accent: "#F07755", AccentDark: "#D85C3C", AccentSoft: "#FFF0EA", AccentText: "#B94527",
            Bg: "#FFF8F4", Card: "#FFFFFF", Border: "#F5DDD3", TextMain: "#2E201C", TextSub: "#7E665F",
            SidebarBg: "#FFFDFB", SideChipBg: "#FFF0E9", NavHoverBg: "#FDF0EA", ChipBg: "#FDF0EB",
            RowBg: "#FFFBF8", InputBg: "#FFFFFF", TrackOff: "#F0D5C8",
            SideText: "#4A332C", SideTextSub: "#B2978E", SideTipAccent: "#D85C3C", SideTipSub: "#856A62",
            SecondaryBg: "#FFF0E9", SecondaryFg: "#4A332C", SecondaryHover: "#FCE6DC",
            FontStack: "Microsoft YaHei UI, Segoe UI", CharacterKey: "theme_char_11",
            DayInk: "#382126", NightTint: "#2E1B20"),
    };

    /// <summary>按编号取主题；编号非法或缺失时返回默认主题 05。</summary>
    public static AppTheme Get(string? id)
    {
        var key = AppConfig.NormalizeThemeId(id);
        foreach (var t in All)
            if (t.Id == key) return t;
        foreach (var t in All)
            if (t.Id == DefaultId) return t;
        return All[0];
    }

    /// <summary>是否娘化主题（01..11 自带专属背景图；00 原生主题无背景图）。</summary>
    public static bool IsMoe(string? id) => AppConfig.NormalizeThemeId(id) != NativeId;

    /// <summary>角色名字（原生主题为「阿布」）。</summary>
    public static string CharacterName(string? id) => L.Get(Get(id).CharacterKey);

    /// <summary>主题完整称呼，如「露米 · 薄荷清风」，用于日志与提示。</summary>
    public static string DisplayName(string? id)
    {
        var t = Get(id);
        return CharacterName(t.Id) + " · " + L.Get("theme_" + t.Id);
    }
}
