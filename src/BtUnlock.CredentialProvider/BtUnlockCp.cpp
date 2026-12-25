#include "BtUnlockCp.h"
#include <algorithm>
#include <cctype>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <cwctype>
#include <fstream>
#include <shlwapi.h>
#include <wincodec.h>
#include <sstream>
#include <vector>

// 诊断日志移至受保护数据目录（仅 SYSTEM 与 Administrators 可访问），
// 单文件上限 1 MB、最多 2 份轮转备份；仅记录状态与返回码，绝不记录密码、用户名或完整 MAC。
static const wchar_t* kCpLogFile = L"C:\\ProgramData\\BtUnlock\\btunlock-cp.log";
static const LONGLONG kCpMaxLogBytes = 1024LL * 1024LL;
static const int kCpMaxBackups = 2;
static std::mutex g_cpLogMutex;

static void RotateCpLogLocked()
{
    HANDLE h = CreateFileW(kCpLogFile, GENERIC_READ,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    LARGE_INTEGER sz{};
    bool tooBig = GetFileSizeEx(h, &sz) && sz.QuadPart >= kCpMaxLogBytes;
    CloseHandle(h);
    if (!tooBig) return;

    wchar_t oldest[MAX_PATH];
    swprintf(oldest, MAX_PATH, L"%s.%d", kCpLogFile, kCpMaxBackups);
    DeleteFileW(oldest);
    for (int i = kCpMaxBackups - 1; i >= 1; --i)
    {
        wchar_t src[MAX_PATH], dst[MAX_PATH];
        swprintf(src, MAX_PATH, L"%s.%d", kCpLogFile, i);
        swprintf(dst, MAX_PATH, L"%s.%d", kCpLogFile, i + 1);
        MoveFileExW(src, dst, MOVEFILE_REPLACE_EXISTING);
    }
    wchar_t first[MAX_PATH];
    swprintf(first, MAX_PATH, L"%s.1", kCpLogFile);
    MoveFileExW(kCpLogFile, first, MOVEFILE_REPLACE_EXISTING);
}

static void CpLog(const char* fmt, ...)
{
    char body[1024];
    SYSTEMTIME st;
    GetLocalTime(&st);
    int n = snprintf(body, sizeof(body), "%02d-%02d %02d:%02d:%02d.%03d [pid %lu] ",
                     st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds,
                     (unsigned long)GetCurrentProcessId());
    if (n < 0) n = 0;
    va_list ap;
    va_start(ap, fmt);
    int m = vsnprintf(body + n, sizeof(body) - (size_t)n - 2, fmt, ap);
    va_end(ap);
    if (m < 0) m = 0;
    n += m;
    if (n > (int)sizeof(body) - 2) n = (int)sizeof(body) - 2;
    body[n++] = '\r';
    body[n++] = '\n';
    std::lock_guard<std::mutex> lock(g_cpLogMutex);
    RotateCpLogLocked();
    HANDLE h = CreateFileW(kCpLogFile, FILE_APPEND_DATA,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    DWORD written = 0;
    WriteFile(h, body, (DWORD)n, &written, nullptr);
    CloseHandle(h);
}

EXTERN_C const CLSID CLSID_BtUnlockProvider =
    { 0x7E6F3A41, 0x9C2B, 0x4D8E, { 0xB1, 0xA5, 0x2F, 0x0C, 0x8D, 0x4E, 0x7A, 0x19 } };
static const IID IID_IClassFactoryLocal =
    { 0x00000001, 0x0000, 0x0000, { 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 } };

static long g_cRefDll = 0;
static HMODULE g_hModule = nullptr;

// ============================ 工具函数 ============================

static std::wstring ToWide(const std::string& utf8)
{
    if (utf8.empty()) return L"";
    int n = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), nullptr, 0);
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), &w[0], n);
    return w;
}

static std::string ReadAllBytes(const std::wstring& path)
{
    // 用 Win32 CreateFileW 而非 std::ifstream：MinGW libstdc++ 对 wchar_t* 路径的
    // 支持不稳定，且在 LogonUI 安全桌面下 std::ifstream 打开宽字符路径可能失败，
    // 导致锁屏磁贴始终回退经典绿锁。CreateFileW 与 CpLog 写日志同源，已被证明在
    // LogonUI 下可用。上限 4 MB，异常文件按失败处理（fail-closed）。
    static const size_t kMaxReadBytes = 4 * 1024 * 1024;
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return {};
    try
    {
        std::string out;
        out.resize(64 * 1024);
        size_t used = 0;
        DWORD rd = 0;
        while (ReadFile(h, &out[used], (DWORD)(out.size() - used), &rd, nullptr) && rd > 0)
        {
            used += rd;
            if (used >= kMaxReadBytes) { used = kMaxReadBytes; break; }
            if (used == out.size()) out.resize(std::min(out.size() * 2, kMaxReadBytes));
        }
        CloseHandle(h);
        out.resize(used);
        return out;
    }
    catch (...)
    {
        CloseHandle(h);
        return {};
    }
}

bool DpapiDecryptUtf8(const std::wstring& path, std::string& outUtf8)
{
    try
    {
        std::string cipher = ReadAllBytes(path);
        if (cipher.empty()) return false;
        DATA_BLOB in{ (DWORD)cipher.size(), (BYTE*)cipher.data() };
        DATA_BLOB out{ 0, nullptr };
        if (!CryptUnprotectData(&in, nullptr, nullptr, nullptr, nullptr,
                                CRYPTPROTECT_LOCAL_MACHINE | CRYPTPROTECT_UI_FORBIDDEN, &out))
            return false;
        outUtf8.assign((const char*)out.pbData, out.cbData);
        SecureZeroMemory(out.pbData, out.cbData);
        LocalFree(out.pbData);
        return true;
    }
    catch (...) { return false; }
}

static const char* FindKey(const std::string& json, const char* key)
{
    std::string needle = std::string("\"") + key + "\"";
    size_t pos = json.find(needle);
    if (pos == std::string::npos) return nullptr;
    const char* p = json.c_str() + pos + needle.size();
    // 跳过冒号前的空白
    while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') ++p;
    if (*p != ':') return nullptr;
    ++p;
    // 关键：客户端写出的 config.json 带缩进（"Key": "value"），冒号后还有空格，也必须跳过
    while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') ++p;
    return p;
}

bool JsonGetString(const std::string& json, const char* key, std::wstring& out)
{
    const char* p = FindKey(json, key);
    if (!p || *p != '"') return false;
    ++p;
    out.clear();
    while (*p && *p != '"')
    {
        if (*p == '\\')
        {
            ++p;
            switch (*p)
            {
            case 'n': out += L'\n'; ++p; break;
            case 'r': out += L'\r'; ++p; break;
            case 't': out += L'\t'; ++p; break;
            case '"': out += L'"';  ++p; break;
            case '\\': out += L'\\'; ++p; break;
            case '/': out += L'/';  ++p; break;
            case 'u':
            {
                unsigned code = 0;
                for (int i = 1; i <= 4 && p[i]; ++i)
                {
                    char c = p[i];
                    code <<= 4;
                    if (c >= '0' && c <= '9') code |= (c - '0');
                    else if (c >= 'a' && c <= 'f') code |= (c - 'a' + 10);
                    else if (c >= 'A' && c <= 'F') code |= (c - 'A' + 10);
                }
                out += (wchar_t)code;
                p += 5;
                break;
            }
            default: out += (wchar_t)(unsigned char)*p; ++p; break;
            }
        }
        else
        {
            // UTF-8 多字节序列按字节解码
            unsigned char c = (unsigned char)*p;
            if (c < 0x80) { out += (wchar_t)c; ++p; }
            else
            {
                int len = (c & 0xE0) == 0xC0 ? 2 : ((c & 0xF0) == 0xE0 ? 3 : 4);
                std::string seq;
                for (int i = 0; i < len && p[i]; ++i) seq += p[i];
                out += ToWide(seq);
                p += len;
            }
        }
    }
    return *p == '"';
}

bool JsonGetBool(const std::string& json, const char* key, bool& out)
{
    const char* p = FindKey(json, key);
    if (!p) return false;
    if (std::strncmp(p, "true", 4) == 0) { out = true; return true; }
    if (std::strncmp(p, "false", 5) == 0) { out = false; return true; }
    return false;
}

bool JsonGetLongLong(const std::string& json, const char* key, long long& out)
{
    const char* p = FindKey(json, key);
    if (!p) return false;
    out = std::strtoll(p, nullptr, 10);
    return true;
}

static std::wstring NormalizeMac(const std::wstring& s)
{
    std::wstring r;
    for (wchar_t c : s)
        if ((c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') || (c >= L'A' && c <= L'F'))
        {
            if (c >= L'a') c = c - L'a' + L'A';
            r += c;
        }
    return r;
}

// 默认 fail-closed：字段缺失、配置不可读或解析失败均视为要求实测连接。
static bool ConfigRequireConnectedLink()
{
    std::string json = ReadAllBytes(kConfigFile);
    bool require = true;
    if (!JsonGetBool(json, "RequireConnectedLink", require)) return true;
    return require;
}

bool LoadPresence(PresenceInfo& info, int maxAgeSec)
{
    std::string json;
    if (!DpapiDecryptUtf8(kPresenceFile, json)) return false;
    JsonGetString(json, "Mac", info.mac);
    JsonGetString(json, "Name", info.name);
    JsonGetString(json, "State", info.state);
    JsonGetBool(json, "AutoSubmit", info.autoSubmit);
    JsonGetBool(json, "Enabled", info.enabled);
    JsonGetBool(json, "RadioOk", info.radioOk);
    info.connected = false;
    JsonGetBool(json, "Connected", info.connected);
    JsonGetLongLong(json, "Timestamp", info.timestamp);
    info.signalAt = 0;
    JsonGetLongLong(json, "SignalAt", info.signalAt);
    long long now = (long long)time(nullptr);
    long long age = now - info.timestamp;
    // 注意：AutoSubmit=false 不是“凭据无效”，而是“手机在场、显示磁贴但等待用户点击解锁”。
    // 是否自动提交由 GetCredentialCount 的 pbAutoLogonWithDefault 决定，这里只校验 Enabled。
    // RadioOk 由写入方实测蓝牙无线电后给出；缺失（旧格式快照）或 false 一律拒绝，
    // 防止系统蓝牙关闭时凭缓存的「在场」快照放行解锁。
    if (!info.enabled || !info.radioOk) return false;
    // RequireConnectedLink 默认 true（配置缺失或不可读时同样为 true，fail-closed）：
    // 快照必须包含代理实测的 Connected=true，否则仅凭广播/缓存的旧快照一律拒绝解锁。
    if (ConfigRequireConnectedLink() && !info.connected) return false;
    if (info.state != L"Present" || info.mac.empty()) return false;
    if (info.timestamp <= 0 || age > maxAgeSec || age < -30) return false;
    // 独立于客户端状态机的最后一道闸门：只接受 8 秒内真实收到过授权手机射频信号
    // （BLE 广播 / 有效 RSSI 采样）的快照。手机蓝牙关闭后该时间戳立即停止更新，
    // 快照即使仍写着 Present、Enabled=true 也无法通过 GetSerialization。
    // 旧格式快照没有 SignalAt（解析为 0）时同样拒绝，保证 fail-closed。
    long long signalAge = now - info.signalAt;
    if (info.signalAt <= 0 || signalAge > 8 || signalAge < -30) return false;
    return true;
}

bool LoadCred(CredInfo& info)
{
    std::string json;
    if (!DpapiDecryptUtf8(kCredFile, json)) return false;
    JsonGetString(json, "Domain", info.domain);
    return JsonGetString(json, "User", info.user) &&
           JsonGetString(json, "Password", info.password);
}

bool IsMacAuthorized(const std::wstring& mac)
{
    std::string json = ReadAllBytes(kConfigFile);
    if (json.empty()) return false;
    std::wstring want = NormalizeMac(mac);
    if (want.size() != 12) return false;

    size_t pos = 0;
    while ((pos = json.find("\"Mac\"", pos)) != std::string::npos)
    {
        std::wstring m;
        if (JsonGetString(json.substr(pos), "Mac", m) && NormalizeMac(m) == want)
            return true;
        pos += 5;
    }
    return false;
}

bool GetHintText(std::wstring& hint)
{
    std::string json = ReadAllBytes(kConfigFile);
    return JsonGetString(json, "LockScreenHintText", hint);
}

// 检测开关状态由客户端写入 config.json，锁屏 / 解锁界面每轮复检都会读取，
// 关闭后无需等待在场快照过期即可立即显示重点提示并阻止提交解锁
bool IsDetectionPaused()
{
    std::string json = ReadAllBytes(kConfigFile);
    bool paused = false;
    return JsonGetBool(json, "Paused", paused) && paused;
}

// 配置闸门：即使存在一份「在场」快照，也必须由 config.json 明确允许才可能解锁。
// 检测关闭、未启用自动解锁或后台检测被禁用时一律拒绝；配置不可读时保守拒绝。
bool ReadConfigGate()
{
    std::string json = ReadAllBytes(kConfigFile);
    if (json.empty()) return false;
    bool paused = false, autoUnlock = false, enabled = false;
    if (!JsonGetBool(json, "AutoUnlock", autoUnlock)) return false;
    if (!JsonGetBool(json, "Enabled", enabled)) return false;
    JsonGetBool(json, "Paused", paused); // 旧配置可能没有该字段，默认视为未暂停
    return !paused && autoUnlock && enabled;
}

// 读取快照中的 RadioOk（不校验时效），用于把「蓝牙适配器不可用」与普通等待区分开并重点提示。
// 旧格式快照没有该字段时返回 false，避免误报蓝牙未开启。
bool LoadRadioOff(bool& radioOff)
{
    radioOff = false;
    std::string json;
    if (!DpapiDecryptUtf8(kPresenceFile, json)) return false;
    bool radioOk = false;
    if (!JsonGetBool(json, "RadioOk", radioOk)) return false;
    radioOff = !radioOk;
    return true;
}

// 读取快照中的 Reconnecting：仅用于在锁屏界面显示「正在重连确认」的实际状态，
// 绝不参与放行解锁（放行仍由 LoadPresence 的 Present + SignalAt 8 秒时效闸门决定）。
bool LoadReconnecting(bool& reconnecting)
{
    reconnecting = false;
    std::string json;
    if (!DpapiDecryptUtf8(kPresenceFile, json)) return false;
    return JsonGetBool(json, "Reconnecting", reconnecting);
}

// 锁屏界面多语言文案（与客户端语言设置同步：zh / en / ja）
struct CpStrings
{
    const wchar_t* title;
    // 大图标磁贴下方的动态标题：按检测模式 / 配置完整性 / 设备连接状态即时改写
    const wchar_t* titleWaiting;
    const wchar_t* titleReady;
    const wchar_t* titleSetup;
    const wchar_t* titleFail;
    const wchar_t* waiting;
    const wchar_t* ready;
    const wchar_t* autoUnlocking;
    const wchar_t* submit;
    const wchar_t* fail;
    const wchar_t* denied;
    const wchar_t* waitDevice;
    const wchar_t* errNoDevice;
    const wchar_t* errNoPwd;
    const wchar_t* errPkg;
    const wchar_t* errReport;
    // 检测关闭时的重点提示：磁贴标题、状态行与提交反馈三处同步醒目呈现
    const wchar_t* pausedTitle;
    const wchar_t* pausedStatus;
    const wchar_t* pausedFail;
    // 电脑蓝牙未开启 / 适配器不可用时的重点提示：磁贴标题、状态行与提交反馈
    const wchar_t* radioOffTitle;
    const wchar_t* radioOffStatus;
    const wchar_t* radioOffFail;
    // 信号暂时丢失、正在做判离线前重连确认时的实际状态提示（不放行解锁）
    const wchar_t* reconnectStatus;
    // 配置闸门未通过（未授权设备 / 未开启自动解锁 / 未保存密码）时的状态提示
    const wchar_t* setupStatus;
};

static const CpStrings kCpZh = {
    L"蓝牙锁 · 蓝牙解锁",
    L"蓝牙锁 · 等待设备靠近", L"蓝牙锁 · 可解锁", L"蓝牙锁 · 待完成设置", L"蓝牙锁 · 暂需密码登录",
    L"等待设备靠近…", L"设备已靠近 · 点击「提交解锁」",
    L"设备已靠近 · 正在解锁…", L"提交解锁",
    L"验证失败，请直接用密码登录，或稍后重试", L"未检测到已授权设备，暂时无法解锁",
    L"等待设备靠近…（也可用密码登录）",
    L"设备不在附近或尚未保存密码，请使用密码或 PIN 登录",
    L"尚未保存 Windows 登录密码，请打开蓝牙锁完成设置",
    L"暂时无法自动解锁，请使用密码登录", L"自动解锁未成功，请使用密码登录",
    L"蓝牙锁 · 检测已关闭",
    L"期间不会自动锁屏，也无法用蓝牙解锁。请用密码登录，进入桌面后开启「蓝牙检测」",
    L"检测已关闭，请用密码登录，进入桌面后开启「蓝牙检测」",
    L"蓝牙锁 · 电脑蓝牙未开启",
    L"期间无法检测设备或用蓝牙解锁。请用密码登录，进入桌面后开启电脑蓝牙",
    L"电脑蓝牙未开启，请用密码登录，进入桌面后开启蓝牙",
    L"信号暂时中断 · 正在重新连接授权设备…（也可用密码登录）",
    L"尚未完成蓝牙锁设置，请使用密码或 PIN 登录"
};
static const CpStrings kCpEn = {
    L"Bluetooth Lock · Unlock",
    L"Bluetooth Lock · Waiting for device", L"Bluetooth Lock · Ready to unlock", L"Bluetooth Lock · Setup needed", L"Bluetooth Lock · Password sign-in",
    L"Waiting for a trusted device…", L"Trusted device nearby · Click \"Submit Unlock\"",
    L"Trusted device nearby · Unlocking…", L"Submit Unlock",
    L"Verification failed. Use your password or try again later",
    L"No trusted device nearby, unlock unavailable",
    L"Waiting for a device… (you can still use your password)",
    L"Device not nearby or no password saved. Use your password or PIN",
    L"No Windows password saved. Open Bluetooth Lock to finish setup",
    L"Automatic unlock unavailable. Please use your password",
    L"Automatic unlock failed. Please use your password",
    L"Bluetooth Lock · Detection OFF",
    L"Bluetooth unlock and auto-lock are unavailable. Use your password, then turn detection back on.",
    L"Detection is OFF. Use your password, then turn detection back on.",
    L"Bluetooth Lock · PC Bluetooth is off",
    L"Devices cannot be detected, and Bluetooth unlock or auto-lock are unavailable. Use your password, then turn on Bluetooth.",
    L"PC Bluetooth is off. Use your password, then turn on Bluetooth.",
    L"Signal temporarily lost · Reconnecting to trusted device… (you can still use your password)",
    L"Bluetooth Lock setup incomplete. Use your password or PIN"
};
static const CpStrings kCpJa = {
    L"Bluetooth Lock · ロック解除",
    L"Bluetooth Lock · デバイス待機中", L"Bluetooth Lock · 解除可能", L"Bluetooth Lock · 設定が必要", L"Bluetooth Lock · パスワードでログイン",
    L"登録済みデバイスを待機中…", L"デバイスが近くにあります · 「ロック解除を送信」をクリック",
    L"デバイスが近くにあります · 解除中…", L"ロック解除を送信",
    L"認証に失敗しました。パスワードでログインするか、後でもう一度お試しください",
    L"登録済みデバイスが近くにないため、解除できません",
    L"デバイスを待機中…（パスワードでもログインできます）",
    L"デバイスが近くにない、またはパスワードが未保存です。パスワードまたは PIN をご利用ください",
    L"Windows パスワードが未保存です。Bluetooth Lock で設定を完了してください",
    L"自動ロック解除を利用できません。パスワードでログインしてください",
    L"自動ロック解除に失敗しました。パスワードでログインしてください",
    L"Bluetooth Lock · 検出オフ",
    L"Bluetooth 解除と自動ロックは利用できません。パスワードでログインし、検出を再度オンにしてください",
    L"検出がオフです。パスワードでログインし、検出を再度オンにしてください",
    L"Bluetooth Lock · PC の Bluetooth がオフ",
    L"デバイスを検出できず、Bluetooth 解除と自動ロックは利用できません。パスワードでログインし、Bluetooth をオンにしてください",
    L"PC の Bluetooth がオフです。パスワードでログインし、Bluetooth をオンにしてください",
    L"信号が一時的に途切れました · 登録済みデバイスに再接続中…（パスワードでもログインできます）",
    L"Bluetooth Lock の設定が未完了です。パスワードまたは PIN でログインしてください"
};

static const CpStrings& GetCpStrings()
{
    std::string json = ReadAllBytes(kConfigFile);
    std::wstring lang;
    if (JsonGetString(json, "Language", lang))
    {
        if (lang == L"en" || lang.substr(0, 2) == L"en") return kCpEn;
        if (lang == L"ja" || lang.substr(0, 2) == L"ja") return kCpJa;
    }
    return kCpZh;
}

static HBITMAP CreateDibSection32(HDC ref, int w, int h, void** bits)
{
    BITMAPINFO bi{};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = w;
    bi.bmiHeader.biHeight = -h;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    return CreateDIBSection(ref, &bi, DIB_RGB_COLORS, bits, nullptr, 0);
}

static void FillRoundRectC(HDC dc, int x0, int y0, int x1, int y1, int r, COLORREF c)
{
    HBRUSH br = CreateSolidBrush(c);
    HPEN pn = CreatePen(PS_SOLID, 1, c);
    HGDIOBJ ob = SelectObject(dc, br), op = SelectObject(dc, pn);
    RoundRect(dc, x0, y0, x1, y1, r * 2, r * 2);
    SelectObject(dc, ob); SelectObject(dc, op);
    DeleteObject(br); DeleteObject(pn);
}

static void FillEllipseC(HDC dc, int x0, int y0, int x1, int y1, COLORREF c)
{
    HBRUSH br = CreateSolidBrush(c);
    HPEN pn = CreatePen(PS_SOLID, 1, c);
    HGDIOBJ ob = SelectObject(dc, br), op = SelectObject(dc, pn);
    Ellipse(dc, x0, y0, x1, y1);
    SelectObject(dc, ob); SelectObject(dc, op);
    DeleteObject(br); DeleteObject(pn);
}

static void FillBoxC(HDC dc, int x0, int y0, int x1, int y1, COLORREF c)
{
    RECT r{ x0, y0, x1, y1 };
    HBRUSH br = CreateSolidBrush(c);
    FillRect(dc, &r, br);
    DeleteObject(br);
}

static void StrokeRuneC(HDC dc, const POINT* pts, int n, int width, COLORREF c)
{
    HPEN pn = CreatePen(PS_SOLID, width, c);
    HGDIOBJ op = SelectObject(dc, pn);
    MoveToEx(dc, pts[0].x, pts[0].y, nullptr);
    for (int i = 1; i < n; ++i) LineTo(dc, pts[i].x, pts[i].y);
    SelectObject(dc, op);
    DeleteObject(pn);
    int r = width / 2;
    for (int i = 0; i < n; ++i)
        FillEllipseC(dc, pts[i].x - r, pts[i].y - r, pts[i].x + r + 1, pts[i].y + r + 1, c);
}

// Logon tile badge: frameless bright-green padlock with white bluetooth rune.
// Windows CPFT_TILE_IMAGE expects a 32bpp top-down DIB with PREMULTIPLIED alpha
// (PixelFormat32bppPARGB). GDI drawing cannot produce alpha or antialiasing, so
// render two high-resolution coverage masks (lock silhouette + rune), box-filter
// them down and compose premultiplied BGRA for each target pixel:
// fully transparent background + smooth edges.
HBITMAP CreateBluetoothBadge(int size)
{
    if (size < 8) size = 8;
    const int SS = 4;                 // 4x4 = 16 samples per output pixel
    const int S = size * SS;
    const float s = S / 1024.0f;
    const double sub = (double)(SS * SS);

    HDC screen = GetDC(nullptr);
    HDC dcM = screen ? CreateCompatibleDC(screen) : nullptr;
    HDC dcR = screen ? CreateCompatibleDC(screen) : nullptr;
    void* mbits = nullptr;
    void* rbits = nullptr;
    HBITMAP bmM = dcM ? CreateDibSection32(dcM, S, S, &mbits) : nullptr;
    HBITMAP bmR = dcR ? CreateDibSection32(dcR, S, S, &rbits) : nullptr;
    if (!screen || !dcM || !dcR || !bmM || !bmR)
    {
        if (bmM) DeleteObject(bmM);
        if (bmR) DeleteObject(bmR);
        if (dcM) DeleteDC(dcM);
        if (dcR) DeleteDC(dcR);
        if (screen) ReleaseDC(nullptr, screen);
        return nullptr;
    }
    HGDIOBJ oldM = SelectObject(dcM, bmM);
    HGDIOBJ oldR = SelectObject(dcR, bmR);

    const COLORREF green = RGB(10, 205, 112);
    const COLORREF white = RGB(255, 255, 255);

    // mask M: full lock silhouette drawn in green on pure black (GDI leaves alpha untouched)
    int cx = (int)(512 * s), cyTop = (int)(392 * s);
    int ro = (int)(300 * s), ri = (int)(172 * s);
    FillEllipseC(dcM, cx - ro, cyTop - ro, cx + ro, cyTop + ro, green);
    FillEllipseC(dcM, cx - ri, cyTop - ri, cx + ri, cyTop + ri, RGB(0, 0, 0));
    FillBoxC(dcM, cx - ro, cyTop, cx - ri, (int)(572 * s), green);
    FillBoxC(dcM, cx + ri, cyTop, cx + ro, (int)(572 * s), green);
    FillRoundRectC(dcM, (int)(96 * s), (int)(452 * s), (int)(928 * s), (int)(960 * s), (int)(150 * s), green);

    // mask R: bluetooth rune strokes (white on pure black)
    int rcx = (int)(512 * s), rcy = (int)(706 * s), rs = (int)(172 * s);
    int rw = (int)std::max(1.0f, 54.0f * s);
    POINT pv[2] = { { rcx, rcy - rs }, { rcx, rcy + rs } };
    POINT pl[5] = {
        { rcx, rcy - rs },
        { (int)(rcx + 0.66f * rs), (int)(rcy - 0.34f * rs) },
        { rcx, rcy },
        { (int)(rcx + 0.66f * rs), (int)(rcy + 0.34f * rs) },
        { rcx, rcy + rs }
    };
    POINT px1[2] = { { (int)(rcx - 0.66f * rs), (int)(rcy - 0.44f * rs) }, { (int)(rcx + 0.66f * rs), (int)(rcy + 0.44f * rs) } };
    POINT px2[2] = { { (int)(rcx - 0.66f * rs), (int)(rcy + 0.44f * rs) }, { (int)(rcx + 0.66f * rs), (int)(rcy - 0.44f * rs) } };
    StrokeRuneC(dcR, pv, 2, rw, white);
    StrokeRuneC(dcR, pl, 5, rw, white);
    StrokeRuneC(dcR, px1, 2, rw, white);
    StrokeRuneC(dcR, px2, 2, rw, white);
    GdiFlush();

    // Final bitmap: top-down 32bpp DIB section declared with BITMAPV4HEADER +
    // BI_BITFIELDS and an explicit alpha mask, so WIC / LogonUI recognise the alpha
    // channel (a plain BI_RGB DIB is often treated as opaque BGRX -> black square).
    BITMAPV4HEADER v4{};
    v4.bV4Size = sizeof(BITMAPV4HEADER);
    v4.bV4Width = size;
    v4.bV4Height = -size;
    v4.bV4Planes = 1;
    v4.bV4BitCount = 32;
    v4.bV4V4Compression = BI_BITFIELDS;
    v4.bV4RedMask = 0x00FF0000;
    v4.bV4GreenMask = 0x0000FF00;
    v4.bV4BlueMask = 0x000000FF;
    v4.bV4AlphaMask = 0xFF000000;
    v4.bV4CSType = LCS_sRGB;
    void* obits = nullptr;
    HBITMAP out = CreateDIBSection(nullptr, reinterpret_cast<BITMAPINFO*>(&v4), DIB_RGB_COLORS, &obits, nullptr, 0);
    if (out)
    {
        const BYTE* pm = (const BYTE*)mbits;
        const BYTE* pr = (const BYTE*)rbits;
        BYTE* po = (BYTE*)obits;
        const double invGreen = 1.0 / (sub * 205.0);
        const double invWhite = 1.0 / (sub * 255.0);
        for (int y = 0; y < size; ++y)
        {
            // Hidden background colour for alpha=0 pixels: dark emerald gradient instead
            // of black. Invisible when alpha is honoured; if some renderer ignores alpha
            // the icon still shows a deliberate brand-coloured tile, never a black square.
            double t = size > 1 ? (double)y / (double)(size - 1) : 0.0;
            BYTE bgB = (BYTE)(58.0 + (33.0 - 58.0) * t + 0.5);
            BYTE bgG = (BYTE)(84.0 + (46.0 - 84.0) * t + 0.5);
            BYTE bgR = (BYTE)(12.0 + (6.0 - 12.0) * t + 0.5);
            for (int x = 0; x < size; ++x)
            {
                int sumM = 0, sumR = 0;
                for (int dy = 0; dy < SS; ++dy)
                {
                    const BYTE* qm = pm + ((size_t)(y * SS + dy) * (size_t)S + (size_t)(x * SS)) * 4;
                    const BYTE* qr = pr + ((size_t)(y * SS + dy) * (size_t)S + (size_t)(x * SS)) * 4;
                    for (int dx = 0; dx < SS; ++dx, qm += 4, qr += 4)
                    {
                        sumM += (int)std::max(qm[0], std::max(qm[1], qm[2]));
                        sumR += (int)std::max(qr[0], std::max(qr[1], qr[2]));
                    }
                }
                double mCov = sumM * invGreen; if (mCov > 1.0) mCov = 1.0;
                double rCov = sumR * invWhite; if (rCov > 1.0) rCov = 1.0;
                if (rCov > mCov) rCov = mCov;   // rune sits inside lock body
                int A = (int)(mCov * 255.0 + 0.5);
                if (A > 255) A = 255;
                if (A <= 0)
                {
                    po[0] = bgB; po[1] = bgG; po[2] = bgR; po[3] = 0;
                }
                else
                {
                    double gCov = mCov - rCov;
                    // premultiplied alpha: each colour channel <= alpha
                    int B = (int)(gCov * 112.0 + rCov * 255.0 + 0.5);
                    int G = (int)(gCov * 205.0 + rCov * 255.0 + 0.5);
                    int R = (int)(gCov * 10.0 + rCov * 255.0 + 0.5);
                    if (B > A) B = A;
                    if (G > A) G = A;
                    if (R > A) R = A;
                    po[0] = (BYTE)B; po[1] = (BYTE)G; po[2] = (BYTE)R; po[3] = (BYTE)A;
                }
                po += 4;
            }
        }
    }

    SelectObject(dcM, oldM);
    SelectObject(dcR, oldR);
    DeleteObject(bmM);
    DeleteObject(bmR);
    DeleteDC(dcM);
    DeleteDC(dcR);
    ReleaseDC(nullptr, screen);
    return out;
}

template <typename T>
struct CpComHolder
{
    T* p = nullptr;
    ~CpComHolder() { if (p) p->Release(); }
    T* operator->() const { return p; }
};

// 仅用于锁屏磁贴绘图的主题编号读取；绝不参与在场判定、配置闸门或解锁放行。
static std::wstring ReadThemeIdForBadge()
{
    std::string json = ReadAllBytes(kConfigFile);
    std::wstring id;
    if (!JsonGetString(json, "ThemeId", id)) return L"05";
    if (id.size() == 1) id = std::wstring(L"0") + id;
    if (id.size() != 2 || id[0] != L'0' || id[1] < L'0' || id[1] > L'9') return L"05";
    // 合法范围 00..11；其余回落默认 05
    if (id[0] == L'1' && id[1] > L'1') return L"05";
    return id;
}

// 锁屏「蓝牙锁」磁贴图标：按当前主题从安装目录直读预渲染的 192x192 32bpp 预乘 BGRA 贴图
// （Assets\tile-badges\tile-XX.bin，00 原生 / 01..11 蓝牙娘），全程不依赖 WIC / COM，
// 避免 LogonUI 安全桌面下 WIC 不可用导致磁贴始终停留在经典绿锁。
// 读取失败时再尝试 WIC 解码头像 PNG，最终回退经典绿色挂锁；不改动任何解锁与安全逻辑。
static HBITMAP CreateThemeBadge(int size)
{
    wchar_t path[MAX_PATH]{};
    if (g_hModule)
    {
        DWORD n = GetModuleFileNameW(g_hModule, path, MAX_PATH);
        if (n > 0 && n < MAX_PATH) PathRemoveFileSpecW(path);
    }
    if (!path[0])
    {
        GetModuleFileNameW(nullptr, path, MAX_PATH);
        PathRemoveFileSpecW(path);
    }
    const std::wstring themeId = ReadThemeIdForBadge();

    // 首选：预渲染原始 BGRA，LogonUI 下零 COM 依赖，切换主题后立即生效
    const int kTileSize = 192;
    wchar_t rawPath[MAX_PATH];
    // 不能用 PathAppendW 拼接文件名片段：它会在每段前自动补 '\\'，
    // 把 tile- + 01 + .bin 拼成 tile-\01\.bin。直接用 swprintf 一次成型。
    swprintf(rawPath, MAX_PATH, L"%s\\Assets\\tile-badges\\tile-%s.bin", path, themeId.c_str());
    std::string raw = ReadAllBytes(rawPath);
    CpLog("tile badge: path=%ls exists=%d raw=%zu", rawPath, (int)PathFileExistsW(rawPath), raw.size());
    if (raw.size() == (size_t)kTileSize * (size_t)kTileSize * 4)
    {
        // 按 LogonUI 请求的尺寸输出（高 DPI 下 size != 192），直接对预乘 BGRA 做双线性缩放，
        // 避免返回固定 192x192 导致高 DPI 磁贴被拉伸或拒绝。
        BITMAPV4HEADER v4{};
        v4.bV4Size = sizeof(BITMAPV4HEADER);
        v4.bV4Width = size;
        v4.bV4Height = -size;
        v4.bV4Planes = 1;
        v4.bV4BitCount = 32;
        v4.bV4V4Compression = BI_BITFIELDS;
        v4.bV4RedMask = 0x00FF0000;
        v4.bV4GreenMask = 0x0000FF00;
        v4.bV4BlueMask = 0x000000FF;
        v4.bV4AlphaMask = 0xFF000000;
        v4.bV4CSType = LCS_sRGB;
        void* obits = nullptr;
        HBITMAP tile = CreateDIBSection(nullptr, reinterpret_cast<BITMAPINFO*>(&v4),
                                        DIB_RGB_COLORS, &obits, nullptr, 0);
        if (tile && obits)
        {
            const BYTE* src = reinterpret_cast<const BYTE*>(raw.data());
            BYTE* dst = reinterpret_cast<BYTE*>(obits);
            if (size == kTileSize)
            {
                memcpy(dst, src, raw.size());
            }
            else
            {
                for (int y = 0; y < size; ++y)
                {
                    double gy = (y + 0.5) * kTileSize / size - 0.5;
                    int y0 = std::max(0, std::min(kTileSize - 1, (int)floor(gy)));
                    int y1 = std::min(kTileSize - 1, y0 + 1);
                    double wy = std::max(0.0, std::min(1.0, gy - y0));
                    for (int x = 0; x < size; ++x)
                    {
                        double gx = (x + 0.5) * kTileSize / size - 0.5;
                        int x0 = std::max(0, std::min(kTileSize - 1, (int)floor(gx)));
                        int x1 = std::min(kTileSize - 1, x0 + 1);
                        double wx = std::max(0.0, std::min(1.0, gx - x0));
                        const BYTE* p00 = src + ((size_t)y0 * kTileSize + x0) * 4;
                        const BYTE* p10 = src + ((size_t)y0 * kTileSize + x1) * 4;
                        const BYTE* p01 = src + ((size_t)y1 * kTileSize + x0) * 4;
                        const BYTE* p11 = src + ((size_t)y1 * kTileSize + x1) * 4;
                        BYTE* q = dst + ((size_t)y * size + x) * 4;
                        for (int c = 0; c < 4; ++c)
                        {
                            double top = p00[c] * (1.0 - wx) + p10[c] * wx;
                            double bot = p01[c] * (1.0 - wx) + p11[c] * wx;
                            q[c] = (BYTE)(top * (1.0 - wy) + bot * wy + 0.5);
                        }
                    }
                }
            }
            CpLog("tile badge: theme=%ls size=%d src=raw", themeId.c_str(), size);
            return tile;
        }
        if (tile) DeleteObject(tile);
    }
    CpLog("tile badge: theme=%ls size=%d src=fallback (raw=%zu)", themeId.c_str(), size, raw.size());

    // 兼容回退：旧版本没有 tile-badges 时仍可用 WIC 解码 PNG
    wchar_t pngPath[MAX_PATH];
    swprintf(pngPath, MAX_PATH, L"%s\\Assets\\avatar\\avatar-%s.png", path, themeId.c_str());
    if (!PathFileExistsW(pngPath)) return CreateBluetoothBadge(size);

    HRESULT co = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    bool coOwner = SUCCEEDED(co);
    HBITMAP out = nullptr;
    do
    {
        CpComHolder<IWICImagingFactory> factory;
        if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
                                    IID_PPV_ARGS(&factory.p)))) break;
        CpComHolder<IWICStream> stream;
        if (FAILED(factory->CreateStream(&stream.p))) break;
        if (FAILED(stream->InitializeFromFilename(pngPath, GENERIC_READ))) break;
        CpComHolder<IWICBitmapDecoder> decoder;
        if (FAILED(factory->CreateDecoderFromStream(stream.p, nullptr,
                                                    WICDecodeMetadataCacheOnDemand, &decoder.p))) break;
        CpComHolder<IWICBitmapFrameDecode> frame;
        if (FAILED(decoder->GetFrame(0, &frame.p))) break;
        CpComHolder<IWICFormatConverter> conv;
        if (FAILED(factory->CreateFormatConverter(&conv.p))) break;
        if (FAILED(conv->Initialize(frame.p, GUID_WICPixelFormat32bppPBGRA,
                                    WICBitmapDitherTypeNone, nullptr, 0,
                                    WICBitmapPaletteTypeCustom))) break;
        CpComHolder<IWICBitmapScaler> scaler;
        if (FAILED(factory->CreateBitmapScaler(&scaler.p))) break;
        if (FAILED(scaler->Initialize(conv.p, (UINT)size, (UINT)size,
                                      WICBitmapInterpolationModeFant))) break;

        BITMAPV4HEADER v4{};
        v4.bV4Size = sizeof(BITMAPV4HEADER);
        v4.bV4Width = size;
        v4.bV4Height = -size;
        v4.bV4Planes = 1;
        v4.bV4BitCount = 32;
        v4.bV4V4Compression = BI_BITFIELDS;
        v4.bV4RedMask = 0x00FF0000;
        v4.bV4GreenMask = 0x0000FF00;
        v4.bV4BlueMask = 0x000000FF;
        v4.bV4AlphaMask = 0xFF000000;
        v4.bV4CSType = LCS_sRGB;
        void* obits = nullptr;
        out = CreateDIBSection(nullptr, reinterpret_cast<BITMAPINFO*>(&v4),
                               DIB_RGB_COLORS, &obits, nullptr, 0);
        if (!out) break;
        memset(obits, 0, (size_t)size * (size_t)size * 4);
        if (FAILED(scaler->CopyPixels(nullptr, (UINT)size * 4,
                                      (UINT)size * (UINT)size * 4,
                                      reinterpret_cast<BYTE*>(obits))))
        {
            DeleteObject(out);
            out = nullptr;
        }
    } while (false);
    if (coOwner) CoUninitialize();
    return out ? out : CreateBluetoothBadge(size);
}

static void AppendPaddedWide(std::vector<BYTE>& buf, const std::wstring& s)
{
    size_t bytes = (s.size() + 1) * sizeof(wchar_t);
    size_t old = buf.size();
    buf.resize(old + bytes, 0);
    memcpy(buf.data() + old, s.c_str(), bytes);
}

HRESULT PackInteractiveLogon(const std::wstring& domain,
                             const std::wstring& user,
                             const std::wstring& password,
                             CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
                             BYTE** prgbSerialization,
                             DWORD* pcbSerialization)
{
    if (!prgbSerialization || !pcbSerialization) return E_POINTER;
    *prgbSerialization = nullptr;
    *pcbSerialization = 0;

    std::wstring d = domain, u = user, p = password;
    if (d == L".") d.clear();
    // 兼容 DOMAIN\user 形式与本地账户空域（本地账户域填计算机名，与微软示例一致）
    size_t slash = u.find(L'\\');
    if (slash != std::wstring::npos)
    {
        if (d.empty()) d = u.substr(0, slash);
        u = u.substr(slash + 1);
    }
    if (d.empty() && u.find(L'@') == std::wstring::npos)
    {
        wchar_t comp[MAX_COMPUTERNAME_LENGTH + 1];
        DWORD cch = MAX_COMPUTERNAME_LENGTH + 1;
        if (GetComputerNameW(comp, &cch)) d = comp;
    }

    std::vector<BYTE> blob;
    size_t offDomain = 0, offUser = 0, offPass = 0;
    try
    {
        blob.resize(sizeof(KERB_INTERACTIVE_UNLOCK_LOGON), 0);
        offDomain = blob.size();  AppendPaddedWide(blob, d);
        offUser   = blob.size();  AppendPaddedWide(blob, u);
        offPass   = blob.size();  AppendPaddedWide(blob, p);
    }
    catch (...)
    {
        if (!blob.empty()) SecureZeroMemory(blob.data(), blob.size());
        return E_OUTOFMEMORY;
    }

    auto* kiul = reinterpret_cast<KERB_INTERACTIVE_UNLOCK_LOGON*>(blob.data());
    kiul->Logon.MessageType = (cpus == CPUS_UNLOCK_WORKSTATION)
        ? KerbWorkstationUnlockLogon : KerbInteractiveLogon;
    kiul->Logon.LogonDomainName.Length = (USHORT)(d.size() * sizeof(wchar_t));
    kiul->Logon.LogonDomainName.MaximumLength = (USHORT)((d.size() + 1) * sizeof(wchar_t));
    // LSA 要求 UNICODE_STRING.Buffer 为相对整个 KERB_INTERACTIVE_UNLOCK_LOGON
    // 起始地址的字节偏移，而不是绝对内存地址
    kiul->Logon.LogonDomainName.Buffer = (PWSTR)offDomain;
    kiul->Logon.UserName.Length = (USHORT)(u.size() * sizeof(wchar_t));
    kiul->Logon.UserName.MaximumLength = (USHORT)((u.size() + 1) * sizeof(wchar_t));
    kiul->Logon.UserName.Buffer = (PWSTR)offUser;
    kiul->Logon.Password.Length = (USHORT)(p.size() * sizeof(wchar_t));
    kiul->Logon.Password.MaximumLength = (USHORT)((p.size() + 1) * sizeof(wchar_t));
    kiul->Logon.Password.Buffer = (PWSTR)offPass;
    kiul->LogonId.LowPart = 0;
    kiul->LogonId.HighPart = 0;

    BYTE* out = (BYTE*)CoTaskMemAlloc(blob.size());
    if (!out) return E_OUTOFMEMORY;
    memcpy(out, blob.data(), blob.size());
    SecureZeroMemory(blob.data(), blob.size());
    *prgbSerialization = out;
    *pcbSerialization = (DWORD)blob.size();
    return S_OK;
}

using PFN_LsaLookupAuthenticationPackage = NTSTATUS(NTAPI*)(LSA_HANDLE, PLSA_STRING, PULONG);
using PFN_LsaConnectUntrusted = NTSTATUS(NTAPI*)(void**);

bool RetrieveNegotiateAuthPackage(ULONG& ulAuthPackage)
{
    ulAuthPackage = 0;
    HMODULE hMod = GetModuleHandleW(L"sspicli.dll");
    if (!hMod) hMod = LoadLibraryW(L"sspicli.dll");
    auto pfnConnect = hMod ? (PFN_LsaConnectUntrusted)GetProcAddress(hMod, "LsaConnectUntrusted") : nullptr;
    auto pfnLookup = hMod ? (PFN_LsaLookupAuthenticationPackage)GetProcAddress(hMod, "LsaLookupAuthenticationPackage") : nullptr;
    if (!pfnConnect || !pfnLookup)
    {
        CpLog("NegotiatePkg: sspicli exports missing h=%p connect=%p lookup=%p",
              (void*)hMod, (void*)pfnConnect, (void*)pfnLookup);
        return false;
    }

    LSA_HANDLE hLsa = nullptr;
    NTSTATUS st = pfnConnect((void**)&hLsa);
    CpLog("LsaConnectUntrusted status=0x%08lX h=%p", (unsigned long)st, (void*)hLsa);
    if (!NT_SUCCESS(st) || !hLsa) return false;

    const char* name = "Negotiate";
    LSA_STRING pkg{ (USHORT)strlen(name), (USHORT)(strlen(name) + 1), const_cast<PCHAR>(name) };
    NTSTATUS st2 = pfnLookup(hLsa, &pkg, &ulAuthPackage);
    LsaClose(hLsa);
    CpLog("LsaLookupAuthenticationPackage status=0x%08lX pkg=%lu", (unsigned long)st2, (unsigned long)ulAuthPackage);
    if (!NT_SUCCESS(st2)) { ulAuthPackage = 0; return false; }
    return true;
}

// ============================ 前置声明 ============================

class CBtUnlockProvider;

// ============================ Credential ============================

class CBtUnlockCredential : public ICredentialProviderCredential
{
public:
    explicit CBtUnlockCredential(CBtUnlockProvider* pProvider) : m_pProvider(pProvider) {}
    virtual ~CBtUnlockCredential() = default;

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ICredentialProviderCredential))
            *ppv = static_cast<ICredentialProviderCredential*>(this);
        else return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_cRef); }
    STDMETHODIMP_(ULONG) Release() override
    {
        ULONG r = InterlockedDecrement(&m_cRef);
        if (r == 0) delete this;
        return r;
    }

    // ICredentialProviderCredential
    STDMETHODIMP Advise(ICredentialProviderCredentialEvents* pcpce) override
    {
        ICredentialProviderCredentialEvents* old = nullptr;
        {
            std::lock_guard<std::mutex> lock(m_eventsMutex);
            if (pcpce) pcpce->AddRef();
            old = m_pEvents;
            m_pEvents = pcpce;
        }
        if (old) old->Release();
        return S_OK;
    }
    STDMETHODIMP UnAdvise() override
    {
        ICredentialProviderCredentialEvents* old = nullptr;
        {
            std::lock_guard<std::mutex> lock(m_eventsMutex);
            old = m_pEvents;
            m_pEvents = nullptr;
        }
        if (old) old->Release();
        return S_OK;
    }
    STDMETHODIMP SetSelected(BOOL* pbAutoLogon) override;
    STDMETHODIMP SetDeselected() override { return S_OK; }
    STDMETHODIMP GetFieldState(DWORD dwFieldID, CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs,
                               CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis) override
    {
        if (!pcpfs || !pcpfis || dwFieldID >= 4) return E_INVALIDARG;
        // 提交按钮仅在选中 BtUnlock 磁贴时显示，避免干扰其他登录方式
        *pcpfs = (dwFieldID == 3) ? CPFS_DISPLAY_IN_SELECTED_TILE : CPFS_DISPLAY_IN_BOTH;
        // 关键：本磁贴没有任何可编辑输入框，若提交按钮不取得焦点，LogonUI 会把
        // Enter / 空格交给磁贴列表或默认密码框，永远不会调用 GetSerialization，
        // 表现为「键盘按 Enter / 空格无法解锁」。CPFIS_FOCUSED 让提交按钮成为
        // 键盘默认目标，Enter 与空格即可激活提交，与鼠标左键点击等价。
        *pcpfis = (dwFieldID == 3) ? CPFIS_FOCUSED : CPFIS_NONE;
        return S_OK;
    }
    STDMETHODIMP GetStringValue(DWORD dwFieldID, PWSTR* ppwsz) override;
    // 0 = 磁贴图标（跟随当前主题；读取失败时回退经典绿色挂锁）
    STDMETHODIMP GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp) override
    {
        if (!phbmp) return E_POINTER;
        if (dwFieldID != 0) return E_INVALIDARG;
        int sz = 192;
        HDC sdc = GetDC(nullptr);
        if (sdc)
        {
            int dpi = GetDeviceCaps(sdc, LOGPIXELSX);
            ReleaseDC(nullptr, sdc);
            if (dpi >= 96 && dpi <= 480) sz = MulDiv(192, dpi, 96);
        }
        *phbmp = CreateThemeBadge(sz);
        return *phbmp ? S_OK : E_FAIL;
    }
    STDMETHODIMP GetCheckboxValue(DWORD, BOOL*, PWSTR*) override { return E_NOTIMPL; }
    STDMETHODIMP GetSubmitButtonValue(DWORD dwFieldID, DWORD* pdwAdjacentTo) override
    {
        if (!pdwAdjacentTo) return E_POINTER;
        if (dwFieldID != 3) return E_INVALIDARG;
        *pdwAdjacentTo = 2; // 按钮紧邻状态行下方
        return S_OK;
    }
    STDMETHODIMP GetComboBoxValueCount(DWORD, DWORD*, DWORD*) override { return E_NOTIMPL; }
    STDMETHODIMP GetComboBoxValueAt(DWORD, DWORD, PWSTR*) override { return E_NOTIMPL; }
    STDMETHODIMP SetStringValue(DWORD, PCWSTR) override { return E_NOTIMPL; }
    STDMETHODIMP SetCheckboxValue(DWORD, BOOL) override { return E_NOTIMPL; }
    STDMETHODIMP SetComboBoxSelectedValue(DWORD, DWORD) override { return E_NOTIMPL; }
    STDMETHODIMP CommandLinkClicked(DWORD dwFieldID) override;
    STDMETHODIMP GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
                                  CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
                                  PWSTR* ppszOptionalStatusText,
                                  CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon) override;
    STDMETHODIMP ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
                              PWSTR* ppszOptionalStatusText,
                              CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon) override;

    /// <summary>仅文字变化时局部刷新磁贴下方标题（字段 1）与状态行（字段 2）。
    /// 成功推送才更新缓存；失败或 LogonUI 忽略 CredentialsChanged 时，下一轮复检仍会立即重试，
    /// 保证手机重新连上后「可解锁」文案第一时间呈现，不滞留旧的「不可解锁」提示。</summary>
    void UpdateTileText(const std::wstring& title, const std::wstring& status)
    {
        // 串行化不同线程（worker 与 LogonUI 点击回调）的 SetFieldString 调用
        std::lock_guard<std::mutex> serial(m_textUpdateMutex);
        bool needTitle, needStatus;
        {
            std::lock_guard<std::mutex> lock(m_textMutex);
            needTitle = m_lastTitle != title;
            needStatus = m_lastStatus != status;
            if (!needTitle && !needStatus) return;
        }
        ICredentialProviderCredentialEvents* ev = nullptr;
        {
            std::lock_guard<std::mutex> lock(m_eventsMutex);
            ev = m_pEvents;
            if (ev) ev->AddRef();
        }
        if (!ev) return;
        struct Releaser
        {
            ICredentialProviderCredentialEvents* events;
            ~Releaser() { events->Release(); }
        } rel{ ev };
        // 锁外调用 COM 回调，RAII 保证 Release
        if (needTitle)
        {
            HRESULT hr = ev->SetFieldString(this, 1, title.c_str());
            if (SUCCEEDED(hr))
            {
                std::lock_guard<std::mutex> lock(m_textMutex);
                m_lastTitle = title;
            }
            else CpLog("SetFieldString(field=1) FAILED hr=0x%08lX", (unsigned long)hr);
        }
        if (needStatus)
        {
            HRESULT hr = ev->SetFieldString(this, 2, status.c_str());
            if (SUCCEEDED(hr))
            {
                std::lock_guard<std::mutex> lock(m_textMutex);
                m_lastStatus = status;
            }
            else CpLog("SetFieldString(field=2) FAILED hr=0x%08lX", (unsigned long)hr);
        }
    }

private:
    LONG m_cRef = 1;
    CBtUnlockProvider* m_pProvider;
    ICredentialProviderCredentialEvents* m_pEvents = nullptr;
    mutable std::mutex m_eventsMutex;
    mutable std::mutex m_textUpdateMutex;
    mutable std::mutex m_textMutex;
    std::wstring m_lastTitle;
    std::wstring m_lastStatus;
};

// ============================ Provider ============================

class CBtUnlockProvider : public ICredentialProvider
{
public:
    CBtUnlockProvider()
    {
        InterlockedIncrement(&g_cRefDll); // 实例存活期间禁止 DLL 卸载
        m_pCred = new CBtUnlockCredential(this);
        CpLog("Provider created");
    }
    virtual ~CBtUnlockProvider()
    {
        CpLog("Provider destroyed");
        StopWorker();
        UnAdvise();
        if (m_pCred) m_pCred->Release();
        InterlockedDecrement(&g_cRefDll);
    }

    bool HasEvents() const
    {
        std::lock_guard<std::mutex> lock(m_eventsMutex);
        return m_pEvents != nullptr;
    }

    // 跨线程安全调用事件回调：锁内 AddRef 取出，锁外调用，RAII 保证 Release。
    void NotifyCredentialsChanged()
    {
        ICredentialProviderEvents* p = nullptr;
        UINT_PTR ctx = 0;
        {
            std::lock_guard<std::mutex> lock(m_eventsMutex);
            p = m_pEvents;
            ctx = m_dwAdviseContext;
            if (p) p->AddRef();
        }
        if (!p) return;
        struct Releaser
        {
            ICredentialProviderEvents* events;
            ~Releaser() { events->Release(); }
        } rel{ p };
        p->CredentialsChanged(ctx);
    }

    bool IsPresenceReady() const
    {
        return m_ready.load() && (GetTickCount64() - m_lastFailTick.load() >= kFailCooldownMs);
    }
    bool IsDetectionPausedNow() const { return m_detectionPaused.load(); }
    bool IsRadioOffNow() const { return m_radioOff.load(); }
    bool CanAutoSubmit() const { return IsPresenceReady() && m_autoSubmit.load(); }
    // 自动提交 = （手机靠近 且 配置开启全自动提交）或 用户刚点了「立即解锁」
    bool ShouldAutoLogonNow() const { return CanAutoSubmit() || m_submitRequested.load(); }
    bool ConsumeSubmitRequest() { return m_submitRequested.exchange(false); }
    CREDENTIAL_PROVIDER_USAGE_SCENARIO GetUsageScenario() const { return m_cpus; }
    static constexpr ULONGLONG kFailCooldownMs = 30000;
    static constexpr ULONGLONG kDeniedShowMs = 4000;
    static constexpr ULONGLONG kReconnectShowDelayMs = 3000;
    static constexpr ULONGLONG kReconnectMinHoldMs = 2000;

    /// <summary>重连文案去抖：连续 3 秒以上才显示，显示后至少保持 2 秒；只影响文字，不影响解锁判定。</summary>
    void UpdateReconnectTextDebounce(ULONGLONG nowMs)
    {
        bool raw = m_reconnecting.load();
        if (!m_reconnectTextVisible.load())
        {
            if (raw)
            {
                ULONGLONG since = m_reconnectRawSince.load();
                if (since == 0)
                {
                    m_reconnectRawSince.store(nowMs);
                }
                else if (nowMs - since >= kReconnectShowDelayMs)
                {
                    m_reconnectShownAt.store(nowMs);
                    m_reconnectTextVisible.store(true);
                }
            }
            else m_reconnectRawSince.store(0);
        }
        else
        {
            if (raw) m_reconnectRawSince.store(nowMs);
            else if (nowMs - m_reconnectShownAt.load() >= kReconnectMinHoldMs)
            {
                m_reconnectTextVisible.store(false);
                m_reconnectRawSince.store(0);
            }
        }
    }
    void OnAuthFailed()
    {
        // 仅是凭据校验失败：磁贴保持常驻，进入冷却并提示用户
        m_lastFailTick.store(GetTickCount64());
        m_ready.store(false);
        m_submitRequested.store(false);
        CpLog("OnAuthFailed: cooldown started, tile stays visible");
    }
    void OnUnlockLinkClicked()
    {
        ULONGLONG now = GetTickCount64();
        if (!IsPresenceReady())
        {
            // 手机还没靠近或未授权：不提交凭据，仅刷新状态文字提示
            m_deniedTick.store(now);
            m_deniedLogged.store(true);
            CpLog("Unlock link clicked: not ready (ready=%d), show hint only", (int)m_ready.load());
            // 拒绝提示必须可靠刷新静态状态行：走一次重新枚举并同步签名，再补局部推送避免不重绘
            m_lastEnumSig.store(ComputeEnumSig());
            NotifyCredentialsChanged();
            if (m_pCred) m_pCred->UpdateTileText(ComputeTitleText(), ComputeStatusText());
            return;
        }
        m_deniedTick.store(0);
        m_submitRequested.store(true);
        CpLog("Unlock link clicked: presence ready, requesting logon (autoSubmit=%d)", (int)m_autoSubmit.load());
        if (HasEvents())
        {
            // 自动提交确实需要重新枚举；先同步枚举签名避免 worker 再重复触发一次
            m_lastEnumSig.store(ComputeEnumSig());
            NotifyCredentialsChanged();
            if (m_pCred) m_pCred->UpdateTileText(ComputeTitleText(), ComputeStatusText());
        }
        else m_submitRequested.store(false);
    }
    /// <summary>
    /// 影响状态行或磁贴/按钮渲染的离散状态签名。
    /// 只有这些状态发生边沿变化时才重新枚举；稳定期间仍由 SetFieldString 做局部文字刷新，避免频繁重建磁贴。
    /// </summary>
    uint32_t ComputeEnumSig() const
    {
        ULONGLONG now = GetTickCount64();
        bool inCooldown = m_lastFailTick.load() != 0 && (now - m_lastFailTick.load() < kFailCooldownMs);
        bool denied = m_deniedTick.load() != 0 && (now - m_deniedTick.load() < kDeniedShowMs);
        return (ShouldAutoLogonNow() ? 1u : 0u) |
               (m_visible.load() ? 2u : 0u) |
               (m_detectionPaused.load() ? 4u : 0u) |
               (m_radioOff.load() ? 8u : 0u) |
               (m_ready.load() ? 16u : 0u) |
               (m_reconnectTextVisible.load() ? 32u : 0u) |
               (m_autoSubmit.load() ? 64u : 0u) |
               (inCooldown ? 128u : 0u) |
               (denied ? 256u : 0u) |
               (m_gateOk.load() ? 512u : 0u);
    }
    /// <summary>大图标磁贴下方的标题：随检测开关、电脑蓝牙、配置完整性与设备连接状态即时改写。</summary>
    std::wstring ComputeTitleText() const
    {
        const auto& s = GetCpStrings();
        if (m_detectionPaused.load()) return s.pausedTitle;
        if (m_radioOff.load()) return s.radioOffTitle;
        if (!m_gateOk.load()) return s.titleSetup;
        // 验证失败冷却期间标题与状态行保持同一语义，不再显示「等待设备靠近」造成误导
        if (m_lastFailTick.load() != 0 && GetTickCount64() - m_lastFailTick.load() < kFailCooldownMs)
            return s.titleFail;
        return m_ready.load() ? s.titleReady : s.titleWaiting;
    }
    std::wstring ComputeStatusText() const
    {
        const auto& s = GetCpStrings();
        // 检测关闭与电脑蓝牙未开启都属于能力不可用，必须优先于失败冷却、拒绝提示与等待文案醒目常驻
        if (m_detectionPaused.load()) return s.pausedStatus;
        if (m_radioOff.load()) return s.radioOffStatus;
        ULONGLONG now = GetTickCount64();
        if (m_lastFailTick.load() != 0 && now - m_lastFailTick.load() < kFailCooldownMs)
            return s.fail;
        // 设备已重新连上并满足可解锁条件时，可解锁文案优先于任何短暂的否定提示，
        // 不让「无法解锁 / 正在重连」残留到下一次去抖到期才消失
        if (m_ready.load())
            return m_autoSubmit.load() ? s.autoUnlocking : s.ready;
        if (m_deniedTick.load() != 0 && now - m_deniedTick.load() < kDeniedShowMs)
            return s.denied;
        // 配置闸门未通过时优先说明「程序尚未设置完成」，避免误报成单纯「设备未靠近」
        if (!m_gateOk.load()) return s.setupStatus;
        return m_reconnectTextVisible.load() ? s.reconnectStatus : s.waitDevice;
    }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ICredentialProvider))
            *ppv = static_cast<ICredentialProvider*>(this);
        else return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_cRef); }
    STDMETHODIMP_(ULONG) Release() override
    {
        ULONG r = InterlockedDecrement(&m_cRef);
        if (r == 0) delete this;
        return r;
    }

    STDMETHODIMP SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, DWORD) override
    {
        m_cpus = cpus;
        CpLog("SetUsageScenario cpus=%d", (int)cpus);
        if (cpus == CPUS_LOGON || cpus == CPUS_UNLOCK_WORKSTATION)
        {
            m_visible.store(true);
            Evaluate();
            StartWorker();
            return S_OK;
        }
        return E_NOTIMPL;
    }
    STDMETHODIMP SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION*) override { return E_NOTIMPL; }
    STDMETHODIMP Advise(ICredentialProviderEvents* pcpce, UINT_PTR upAdviseContext) override
    {
        CpLog("Advise events=%p ctx=%llu", (void*)pcpce, (unsigned long long)upAdviseContext);
        ICredentialProviderEvents* old = nullptr;
        {
            std::lock_guard<std::mutex> lock(m_eventsMutex);
            if (pcpce) pcpce->AddRef();
            old = m_pEvents;
            m_pEvents = pcpce;
            m_dwAdviseContext = upAdviseContext;
        }
        if (old) old->Release();
        return S_OK;
    }
    STDMETHODIMP UnAdvise() override
    {
        CpLog("UnAdvise");
        ICredentialProviderEvents* old = nullptr;
        {
            std::lock_guard<std::mutex> lock(m_eventsMutex);
            old = m_pEvents;
            m_pEvents = nullptr;
            m_dwAdviseContext = 0;
        }
        if (old) old->Release();
        return S_OK;
    }
    STDMETHODIMP GetCredentialCount(DWORD* pdwCount, DWORD* pdwDefault, BOOL* pbAutoLogonWithDefault) override
    {
        if (!pdwCount || !pdwDefault || !pbAutoLogonWithDefault) return E_POINTER;
        if (m_visible.load())
        {
            // 磁贴常驻：无论蓝牙是否开启/手机是否靠近都显示该登录选项
            *pdwCount = 1;
            *pdwDefault = 0;
            *pbAutoLogonWithDefault = ShouldAutoLogonNow() ? TRUE : FALSE;
        }
        else
        {
            *pdwCount = 0;
            *pdwDefault = CREDENTIAL_PROVIDER_NO_DEFAULT;
            *pbAutoLogonWithDefault = FALSE;
        }
        CpLog("GetCredentialCount -> count=%lu default=%lu autoLogonDefault=%d (visible=%d ready=%d autoSubmit=%d)",
              (unsigned long)*pdwCount, (unsigned long)*pdwDefault, (int)*pbAutoLogonWithDefault,
              (int)m_visible.load(), (int)m_ready.load(), (int)m_autoSubmit.load());
        return S_OK;
    }
    STDMETHODIMP GetCredentialAt(DWORD dwIndex, ICredentialProviderCredential** ppcpc) override
    {
        CpLog("GetCredentialAt idx=%lu", (unsigned long)dwIndex);
        if (!ppcpc || dwIndex != 0 || !m_visible.load()) return E_INVALIDARG;
        m_pCred->AddRef();
        *ppcpc = m_pCred;
        return S_OK;
    }
    STDMETHODIMP GetFieldDescriptorCount(DWORD* pdwCount) override
    {
        if (!pdwCount) return E_POINTER;
        *pdwCount = 4;
        return S_OK;
    }
    STDMETHODIMP GetFieldDescriptorAt(DWORD dwIndex, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppcpfd) override
    {
        if (!ppcpfd || dwIndex >= 4) return E_INVALIDARG;
        struct FieldDef { CREDENTIAL_PROVIDER_FIELD_TYPE type; bool isWaiting; bool isSubmit; };
        // 0: 磁贴图标（绿色挂锁 + 蓝牙符文），1: 标题，2: 状态行，3: 「提交解锁」提交按钮
        // CPFT_SUBMIT_BUTTON 由 WinLogon 渲染为标准按钮，鼠标左键点击、Enter、空格均可触发提交
        static const FieldDef fields[4] = {
            { CPFT_TILE_IMAGE, false, false },
            { CPFT_LARGE_TEXT, false, false },
            { CPFT_SMALL_TEXT, true, false },
            { CPFT_SUBMIT_BUTTON, false, true }
        };
        const auto& s = GetCpStrings();
        // 磁贴下方标题（字段 1）按当前模式动态生成，字段 0 保留固定无障碍名称
        std::wstring label;
        if (dwIndex == 0) label = s.title;
        else if (dwIndex == 1) label = ComputeTitleText();
        else if (dwIndex == 2) label = s.waiting;
        else label = s.submit;
        auto* fd = (CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*)CoTaskMemAlloc(sizeof(CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR));
        if (!fd) return E_OUTOFMEMORY;
        ZeroMemory(fd, sizeof(*fd));
        fd->dwFieldID = dwIndex;
        fd->cpft = fields[dwIndex].type;
        fd->guidFieldType = GUID_NULL;
        if (FAILED(SHStrDupW(label.c_str(), &fd->pszLabel)))
        {
            CoTaskMemFree(fd);
            return E_OUTOFMEMORY;
        }
        *ppcpfd = fd;
        return S_OK;
    }

private:
    void Evaluate()
    {
        if (m_cpus != CPUS_LOGON && m_cpus != CPUS_UNLOCK_WORKSTATION) return;
        // 每 400ms 复检检测开关、配置闸门与蓝牙无线电状态；任一不满足时立即屏蔽解锁并显示重点提示
        bool paused = IsDetectionPaused();
        m_detectionPaused.store(paused);
        bool gateOk = ReadConfigGate();
        m_gateOk.store(gateOk);
        bool radioOff = false;
        LoadRadioOff(radioOff);
        m_radioOff.store(radioOff);
        bool reconnecting = false;
        LoadReconnecting(reconnecting);
        m_reconnecting.store(reconnecting && !paused && !radioOff);
        UpdateReconnectTextDebounce(GetTickCount64());
        PresenceInfo pr;
        bool presenceOk = LoadPresence(pr);
        bool presenceReady = gateOk && presenceOk && pr.enabled && IsMacAuthorized(pr.mac) && !paused && !radioOff;
        // 手机重新连上并通过授权 / 实测链路校验的瞬间，立即清除上一次验证失败冷却与短暂否定提示：
        // 否则锁屏标题与状态行会在设备已经可提交解锁后仍滞留 30 秒「等待设备靠近 / 验证失败」。
        if (presenceReady && !m_presenceReady.load())
        {
            m_lastFailTick.store(0);
            m_deniedTick.store(0);
            m_deniedLogged.store(false);
            m_reconnectRawSince.store(0);
            m_reconnectShownAt.store(0);
            m_reconnectTextVisible.store(false);
        }
        m_presenceReady.store(presenceReady);
        m_autoSubmit.store(pr.autoSubmit);
        ULONGLONG now = GetTickCount64();
        bool inCooldown = m_lastFailTick.load() != 0 && (now - m_lastFailTick.load() < kFailCooldownMs);
        bool ready = presenceReady && !inCooldown;
        bool denied = m_deniedTick.load() != 0 && (now - m_deniedTick.load() < kDeniedShowMs);
        if (m_deniedLogged.load() && !denied)
        {
            m_deniedLogged.store(false);
            CpLog("Unlock denied hint expired");
        }
        // 设备重新上线并进入可解锁状态的瞬间，立即清除「暂时无法解锁」与重连去抖保持，
        // 避免旧否定提示在 2~4 秒内继续覆盖「可解锁」文案
        if (ready && !m_ready.load())
        {
            m_deniedTick.store(0);
            m_deniedLogged.store(false);
            m_reconnectRawSince.store(0);
            m_reconnectShownAt.store(0);
            m_reconnectTextVisible.store(false);
        }
        m_ready.store(ready);
        // 可解锁状态切换（ready/去抖重连文案/冷却与拒绝提示边沿）必须重新枚举以刷新
        // GetCredentialCount 与字段描述符；同时调用 SetFieldString 局部推送标题与状态行，
        // 双通道保证 LogonUI 即使缓存了静态文本也能第一时间显示「可解锁」。
        uint32_t enumSig = ComputeEnumSig();
        std::wstring title = ComputeTitleText();
        std::wstring status = ComputeStatusText();
        if (enumSig != m_lastEnumSig.exchange(enumSig))
        {
            CpLog("Evaluate: enum sig=%u presenceOk=%d ready=%d autoSubmit=%d cooldown=%d denied=%d paused=%d radioOff=%d gateOk=%d reconnectText=%d",
                  enumSig, (int)presenceOk, (int)ready, (int)m_autoSubmit.load(), (int)inCooldown, (int)denied,
                  (int)paused, (int)radioOff, (int)gateOk, (int)m_reconnectTextVisible.load());
            if (presenceOk && !IsMacAuthorized(pr.mac))
                CpLog("Evaluate: snapshot mac NOT authorized in config");
            NotifyCredentialsChanged();
        }
        if (m_pCred) m_pCred->UpdateTileText(title, status);
    }

    void StartWorker()
    {
        if (m_workerRunning.exchange(true)) return;
        m_stop = false;
        try { m_worker = std::thread([this]() {
            CpLog("worker thread started");
            while (!m_stop.load())
            {
                // 在场状态更快被锁屏组件读到，缩短靠近到可提交解锁与状态文案更新的等待
                std::this_thread::sleep_for(std::chrono::milliseconds(150));
                try { Evaluate(); }
                catch (...)
                {
                    // 任何异常按拒绝解锁处理
                    m_ready.store(false);
                    CpLog("Evaluate FAILED: deny unlock");
                }
            }
            CpLog("worker thread exited");
        }); }
        catch (...)
        {
            CpLog("worker thread creation FAILED");
            m_workerRunning = false;
        }
    }

    void StopWorker()
    {
        m_stop = true;
        if (m_worker.joinable())
        {
            try { m_worker.join(); } catch (...) {}
        }
    }

    LONG m_cRef = 1;
    CREDENTIAL_PROVIDER_USAGE_SCENARIO m_cpus = CPUS_INVALID;
    ICredentialProviderEvents* m_pEvents = nullptr;
    mutable std::mutex m_eventsMutex;
    UINT_PTR m_dwAdviseContext = 0;
    CBtUnlockCredential* m_pCred = nullptr;
    std::atomic<bool> m_visible{ false };
    std::atomic<bool> m_ready{ false };
    std::atomic<bool> m_presenceReady{ false };
    std::atomic<bool> m_gateOk{ false };
    std::atomic<bool> m_detectionPaused{ false };
    std::atomic<bool> m_radioOff{ false };
    std::atomic<bool> m_reconnecting{ false };
    std::atomic<bool> m_autoSubmit{ true };
    std::atomic<bool> m_submitRequested{ false };
    std::atomic<ULONGLONG> m_deniedTick{ 0 };
    std::atomic<bool> m_deniedLogged{ false };
    std::atomic<uint32_t> m_lastEnumSig{ 0xFFFFFFFFu };
    std::atomic<ULONGLONG> m_reconnectRawSince{ 0 };
    std::atomic<ULONGLONG> m_reconnectShownAt{ 0 };
    std::atomic<bool> m_reconnectTextVisible{ false };
    std::atomic<bool> m_workerRunning{ false };
    std::atomic<bool> m_stop{ false };
    std::atomic<ULONGLONG> m_lastFailTick{ 0 };
    std::thread m_worker;
};

// NOTE: 设计行为 —— 验证成功后不注入任何按键/鼠标事件，由用户自己在锁屏界面点击一下再进入桌面。

STDMETHODIMP CBtUnlockCredential::SetSelected(BOOL* pbAutoLogon)
{
    CpLog("SetSelected called");
    if (!pbAutoLogon) return E_POINTER;
    *pbAutoLogon = m_pProvider->ShouldAutoLogonNow() ? TRUE : FALSE;
    CpLog("SetSelected -> pbAutoLogon=%d", (int)*pbAutoLogon);
    return S_OK;
}

STDMETHODIMP CBtUnlockCredential::CommandLinkClicked(DWORD dwFieldID)
{
    CpLog("CommandLinkClicked field=%lu", (unsigned long)dwFieldID);
    // CPFT_SUBMIT_BUTTON 的鼠标左键 / Enter / 空格激活由 LogonUI 派发到此处。
    // 不限制字段 ID：不同版本的 LogonUI 可能传入相邻字段 ID，硬编码 3 会丢掉
    // 键盘提交请求，导致按键无反应。
    m_pProvider->OnUnlockLinkClicked();
    return S_OK;
}

STDMETHODIMP CBtUnlockCredential::GetStringValue(DWORD dwFieldID, PWSTR* ppwsz)
{
    if (!ppwsz || dwFieldID >= 4) return E_INVALIDARG;
    const auto& s = GetCpStrings();
    std::wstring text;
    if (dwFieldID == 0) text = s.title;
    else if (dwFieldID == 1) text = m_pProvider->ComputeTitleText();
    else if (dwFieldID == 2) text = m_pProvider->ComputeStatusText();
    else text = s.submit;
    return SHStrDupW(text.c_str(), ppwsz);
}

STDMETHODIMP CBtUnlockCredential::GetSerialization(
    CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
    PWSTR* ppszOptionalStatusText,
    CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    if (!pcpgsr || !pcpcs) return E_POINTER;
    *ppszOptionalStatusText = nullptr;
    *pcpsiOptionalStatusIcon = CPSI_NONE;
    ZeroMemory(pcpcs, sizeof(*pcpcs));
    bool submitReq = m_pProvider->ConsumeSubmitRequest();
    CpLog("GetSerialization called (userClick=%d)", (int)submitReq);

    try
    {
        // 提交瞬间直接复核配置闸门与无线电状态，不依赖 worker 的 400ms 更新：
        // 检测关闭、未启用自动解锁或电脑蓝牙未开启时一律拒绝，并给出对应的恢复方式
        bool gateNow = ReadConfigGate();
        bool pausedNow = m_pProvider->IsDetectionPausedNow();
        bool radioOffNow = m_pProvider->IsRadioOffNow();
        if (!gateNow || pausedNow || radioOffNow)
        {
            CpLog("GetSerialization blocked: gate=%d paused=%d radioOff=%d",
                  (int)gateNow, (int)pausedNow, (int)radioOffNow);
            *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
            const wchar_t* msg = pausedNow ? GetCpStrings().pausedFail
                : (radioOffNow ? GetCpStrings().radioOffFail : GetCpStrings().errNoDevice);
            SHStrDupW(msg, ppszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_WARNING;
            return S_OK;
        }

        PresenceInfo pr;
        CredInfo cred;
        bool presOk = LoadPresence(pr);
        bool authOk = presOk && IsMacAuthorized(pr.mac);
        bool credOk = authOk && LoadCred(cred);
        CpLog("GetSerialization presOk=%d authOk=%d credOk=%d",
              (int)presOk, (int)authOk, (int)credOk);
        if (!presOk || !authOk || !credOk)
        {
            if (!cred.password.empty())
                SecureZeroMemory(&cred.password[0], cred.password.size() * sizeof(wchar_t));
            *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
            SHStrDupW(GetCpStrings().errNoDevice, ppszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_WARNING;
            m_pProvider->OnAuthFailed();
            return S_OK;
        }

        HRESULT hr = PackInteractiveLogon(cred.domain, cred.user, cred.password,
                                          m_pProvider->GetUsageScenario(),
                                          &pcpcs->rgbSerialization, &pcpcs->cbSerialization);
        if (!cred.password.empty())
            SecureZeroMemory(&cred.password[0], cred.password.size() * sizeof(wchar_t));
        if (FAILED(hr))
        {
            CpLog("GetSerialization ABORT: PackInteractiveLogon hr=0x%08lX", (unsigned long)hr);
            *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
            SHStrDupW(GetCpStrings().errNoPwd, ppszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_ERROR;
            m_pProvider->OnAuthFailed();
            return hr;
        }
        ULONG authPkg = 0;
        if (!RetrieveNegotiateAuthPackage(authPkg))
        {
            CpLog("GetSerialization ABORT: authPkg lookup failed");
            CoTaskMemFree(pcpcs->rgbSerialization);
            pcpcs->rgbSerialization = nullptr;
            pcpcs->cbSerialization = 0;
            *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
            SHStrDupW(GetCpStrings().errPkg, ppszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_ERROR;
            m_pProvider->OnAuthFailed();
            return S_OK;
        }
        pcpcs->ulAuthenticationPackage = authPkg;
        pcpcs->clsidCredentialProvider = CLSID_BtUnlockProvider;
        *pcpgsr = CPGSR_RETURN_CREDENTIAL_FINISHED;
        CpLog("GetSerialization OK: cpus=%d authPkg=%lu cbSerialization=%lu",
              (int)m_pProvider->GetUsageScenario(), (unsigned long)authPkg,
              (unsigned long)pcpcs->cbSerialization);
        return S_OK;
    }
    catch (...)
    {
        // 任何异常都按「拒绝解锁」处理，并释放可能已分配的序列化缓冲区
        CpLog("GetSerialization EXCEPTION: deny unlock");
        if (pcpcs->rgbSerialization)
        {
            CoTaskMemFree(pcpcs->rgbSerialization);
            pcpcs->rgbSerialization = nullptr;
            pcpcs->cbSerialization = 0;
        }
        *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
        SHStrDupW(GetCpStrings().errPkg, ppszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_ERROR;
        m_pProvider->OnAuthFailed();
        return S_OK;
    }
}

STDMETHODIMP CBtUnlockCredential::ReportResult(
    NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
    PWSTR* ppszOptionalStatusText,
    CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    if (ppszOptionalStatusText) *ppszOptionalStatusText = nullptr;
    if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_NONE;
    CpLog("ReportResult status=0x%08lX substatus=0x%08lX", (unsigned long)ntsStatus, (unsigned long)ntsSubstatus);
    if (!NT_SUCCESS(ntsStatus) || !NT_SUCCESS(ntsSubstatus))
    {
        m_pProvider->OnAuthFailed();
        if (ppszOptionalStatusText)
            SHStrDupW(GetCpStrings().errReport, ppszOptionalStatusText);
        if (pcpsiOptionalStatusIcon) *pcpsiOptionalStatusIcon = CPSI_ERROR;
    }
    else
    {
        // 验证成功：保留锁屏界面，等待用户手动点击一下再进入桌面（不注入任何自动点击）
        CpLog("ReportResult OK: waiting for user click on lock screen");
    }
    return S_OK;
}

// ============================ Class Factory ============================

class CBtUnlockClassFactory : public IClassFactory
{
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory))
            *ppv = static_cast<IClassFactory*>(this);
        else return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return (ULONG)InterlockedIncrement(&g_cRefDll); }
    STDMETHODIMP_(ULONG) Release() override { return (ULONG)InterlockedDecrement(&g_cRefDll); }
    STDMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppvObject) override
    {
        if (!ppvObject) return E_POINTER;
        *ppvObject = nullptr;
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* p = new CBtUnlockProvider();
        HRESULT hr = p->QueryInterface(riid, ppvObject);
        p->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL fLock) override
    {
        if (fLock) InterlockedIncrement(&g_cRefDll); else InterlockedDecrement(&g_cRefDll);
        return S_OK;
    }
};

// ============================ DLL 导出 ============================

EXTERN_C HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID rclsid, REFIID riid, void** ppv)
{
    CpLog("DllGetClassObject clsidMatch=%d", (int)IsEqualCLSID(rclsid, CLSID_BtUnlockProvider));
    if (!IsEqualCLSID(rclsid, CLSID_BtUnlockProvider)) return CLASS_E_CLASSNOTAVAILABLE;
    static CBtUnlockClassFactory factory;
    return factory.QueryInterface(riid, ppv);
}

EXTERN_C HRESULT STDAPICALLTYPE DllCanUnloadNow()
{
    return g_cRefDll == 0 ? S_OK : S_FALSE;
}

EXTERN_C HRESULT STDAPICALLTYPE DllRegisterServer()
{
    HMODULE hMod = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       (LPCWSTR)&DllRegisterServer, &hMod);
    wchar_t path[MAX_PATH] = {};
    GetModuleFileNameW(hMod, path, MAX_PATH);
    std::wstring clsid = L"CLSID\\" CLSID_BtUnlockCp;
    HKEY k = nullptr;
    if (RegCreateKeyExW(HKEY_CLASSES_ROOT, clsid.c_str(), 0, nullptr, 0, KEY_ALL_ACCESS, nullptr, &k, nullptr) != ERROR_SUCCESS)
        return SELFREG_E_CLASS;
    const wchar_t* desc = L"BtUnlock Credential Provider";
    RegSetValueExW(k, nullptr, 0, REG_SZ, (const BYTE*)desc, (DWORD)((wcslen(desc) + 1) * sizeof(wchar_t)));
    RegCloseKey(k);

    std::wstring inproc = clsid + L"\\InprocServer32";
    if (RegCreateKeyExW(HKEY_CLASSES_ROOT, inproc.c_str(), 0, nullptr, 0, KEY_ALL_ACCESS, nullptr, &k, nullptr) != ERROR_SUCCESS)
        return SELFREG_E_CLASS;
    RegSetValueExW(k, nullptr, 0, REG_SZ, (const BYTE*)path, (DWORD)((wcslen(path) + 1) * sizeof(wchar_t)));
    const wchar_t* model = L"Apartment";
    RegSetValueExW(k, L"ThreadingModel", 0, REG_SZ, (const BYTE*)model, (DWORD)((wcslen(model) + 1) * sizeof(wchar_t)));
    RegCloseKey(k);

    std::wstring cpkey = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Authentication\\Credential Providers\\" CLSID_BtUnlockCp;
    if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, cpkey.c_str(), 0, nullptr, 0, KEY_ALL_ACCESS, nullptr, &k, nullptr) != ERROR_SUCCESS)
        return SELFREG_E_CLASS;
    const wchar_t* name = L"BtUnlock";
    RegSetValueExW(k, nullptr, 0, REG_SZ, (const BYTE*)name, (DWORD)((wcslen(name) + 1) * sizeof(wchar_t)));
    RegCloseKey(k);
    return S_OK;
}

EXTERN_C HRESULT STDAPICALLTYPE DllUnregisterServer()
{
    RegDeleteTreeW(HKEY_CLASSES_ROOT, L"CLSID\\" CLSID_BtUnlockCp);
    RegDeleteTreeW(HKEY_LOCAL_MACHINE,
        L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Authentication\\Credential Providers\\" CLSID_BtUnlockCp);
    return S_OK;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_hModule = hModule;
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}
