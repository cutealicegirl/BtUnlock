#pragma once

#include <ntstatus.h>
#define WIN32_NO_STATUS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <unknwn.h>
#include <credentialprovider.h>
#include <ntsecapi.h>
#include <wincrypt.h>
#ifndef NT_SUCCESS
#define NT_SUCCESS(Status) (((NTSTATUS)(Status)) >= 0)
#endif
#ifndef SELFREG_E_CLASS
#define SELFREG_E_CLASS MAKE_HRESULT(SEVERITY_ERROR, FACILITY_ITF, 0x0201)
#endif
#include <string>
#include <vector>
#include <atomic>
#include <thread>
#include <mutex>

#define CLSID_BtUnlockCp L"{7E6F3A41-9C2B-4D8E-B1A5-2F0C8D4E7A19}"

EXTERN_C const CLSID CLSID_BtUnlockProvider;

// 由 BtUnlock 客户端写入 ProgramData\BtUnlock 的 DPAPI 机器范围加密文件
static const wchar_t* kDataDir = L"C:\\ProgramData\\BtUnlock";
static const wchar_t* kPresenceFile = L"C:\\ProgramData\\BtUnlock\\presence.bin";
static const wchar_t* kConfigFile   = L"C:\\ProgramData\\BtUnlock\\config.json";
static const wchar_t* kCredFile     = L"C:\\ProgramData\\BtUnlock\\cred.bin";

struct PresenceInfo
{
    std::wstring mac;
    std::wstring name;
    std::wstring state;
    long long    timestamp = 0;
    long long    signalAt = 0;   // 最近一次射频层一手信号（Unix 秒），旧格式快照为 0
    bool         autoSubmit = false;
    bool         enabled = false;
    bool         radioOk = false;
    bool         connected = false;  // 代理实测已配对且 ACL 链路连通；旧格式快照缺失时拒绝解锁
};

struct CredInfo
{
    std::wstring user;
    std::wstring password;
    std::wstring domain;
};

// DPAPI 机器范围解密（与 .NET 侧 CryptProtectData(CRYPTPROTECT_LOCAL_MACHINE) 一致）
bool DpapiDecryptUtf8(const std::wstring& path, std::string& outUtf8);
// 极简 JSON 字符串取值（支持 \" \\ \uXXXX 转义，足够解析 System.Text.Json 输出）
bool JsonGetString(const std::string& json, const char* key, std::wstring& out);
bool JsonGetBool(const std::string& json, const char* key, bool& out);
bool JsonGetLongLong(const std::string& json, const char* key, long long& out);
bool LoadPresence(PresenceInfo& info, int maxAgeSec = 10);
bool LoadCred(CredInfo& info);
bool IsMacAuthorized(const std::wstring& mac);
bool GetHintText(std::wstring& hint);

// 生成锁屏磁贴用的蓝牙徽章位图
HBITMAP CreateBluetoothBadge(int size);

// 将 KERB_INTERACTIVE_UNLOCK_LOGON 打包为 Winlogon 可接受的序列化缓冲区
HRESULT PackInteractiveLogon(const std::wstring& domain,
                             const std::wstring& user,
                             const std::wstring& password,
                             CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
                             BYTE** prgbSerialization,
                             DWORD* pcbSerialization);
// 查询 Negotiate 认证包号。注意本包号在本机可能为 0（合法值），必须用返回值判断成功
bool RetrieveNegotiateAuthPackage(ULONG& outPackage);
