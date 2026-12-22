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

    public static void Write(PresenceSnapshot snapshot)
    {
        var now = Environment.TickCount64;
        if (now - _lastWrite < 800) return; // 限制写入频率
        _lastWrite = now;
        try
        {
            Dpapi.WriteProtectedJson(AppConfig.PresencePath, snapshot);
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
