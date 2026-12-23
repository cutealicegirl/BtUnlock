using System.Text.Json;
using BtUnlock.Models;

namespace BtUnlock.Services;

public sealed class PresenceSnapshot
{
    public string Mac { get; set; } = "";
    public string Name { get; set; } = "";
    public string State { get; set; } = "Unknown";
    public long Timestamp { get; set; }
    public bool AutoSubmit { get; set; }
    public bool Enabled { get; set; }
}

/// <summary>
/// 将实时在场状态以 DPAPI 机器范围加密写入 ProgramData，供 LogonUI 中的凭据提供程序读取。
/// 凭据提供程序只接受 10 秒内刷新且 MAC 在授权列表中的状态，防止重放。
/// </summary>
public static class PresenceStore
{
    private static long _lastWrite;
    private static long _lastSuccessWrite;
    private static string _lastContent = "";

    public static void Write(PresenceSnapshot snapshot)
    {
        var now = Environment.TickCount64;
        if (now - _lastWrite < 800) return; // 限制写入频率
        // 内容未变化且 4 秒内已成功刷新，则跳过 DPAPI 加密与磁盘写入；
        // 锁屏组件要求 10 秒内刷新，状态变化会立即写入，不影响解锁响应
        var content = $"{snapshot.Mac}|{snapshot.Name}|{snapshot.State}|{snapshot.AutoSubmit}|{snapshot.Enabled}";
        if (content == _lastContent && now - _lastSuccessWrite < 4000) return;
        _lastWrite = now;
        try
        {
            Dpapi.WriteProtectedJson(AppConfig.PresencePath, snapshot);
            _lastSuccessWrite = Environment.TickCount64;
            _lastContent = content;
        }
        catch { }
    }

    public static void WriteNow(PresenceSnapshot snapshot)
    {
        _lastWrite = 0;
        Write(snapshot);
    }

    public static void Clear()
    {
        try { if (File.Exists(AppConfig.PresencePath)) File.Delete(AppConfig.PresencePath); }
        catch { }
    }
}
