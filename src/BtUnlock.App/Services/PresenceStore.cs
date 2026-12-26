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
    /// <summary>CP 放行闸门：只有锁屏 / 登录界面且自动解锁条件全部满足时才为 true；
    /// 桌面常驻阶段恒为 false，确保「可解锁」状态不会在桌面被置位。</summary>
    public bool Enabled { get; set; }
    /// <summary>写入方确认本机蓝牙无线电真实可用；为 false 时锁屏组件一律拒绝解锁并给出重点提示。</summary>
    public bool RadioOk { get; set; }
    /// <summary>
    /// 最近一次「射频层一手信号」的 Unix 秒（真实 BLE 广播 / 有效 RSSI 采样），
    /// 绝不由状态机结论、连接缓存或系统设备容器刷新。锁屏组件独立校验它的时效，
    /// 即使客户端在场判定出错，手机蓝牙关闭后也无法凭缓存快照放行解锁。
    /// </summary>
    public long SignalAt { get; set; }
    /// <summary>是否处于判离线前的限时重连确认阶段；仅用于锁屏界面展示实际状态，不参与放行解锁。</summary>
    public bool Reconnecting { get; set; }
    /// <summary>是否实测已配对且链路连通；锁屏组件独立校验，缺失或 false 一律拒绝解锁（fail-closed）。</summary>
    public bool Connected { get; set; }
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
        // 内容未变化且 4 秒内已成功刷新，则跳过 DPAPI 加密与磁盘写入；
        // 状态变化（例如刚确认手机在场）立即写入，避免 800ms 节流拖慢解锁响应
        var content = $"{snapshot.Mac}|{snapshot.Name}|{snapshot.State}|{snapshot.AutoSubmit}|{snapshot.Enabled}|{snapshot.RadioOk}|{snapshot.Reconnecting}|{snapshot.Connected}|{snapshot.SignalAt}";
        bool changed = content != _lastContent;
        if (!changed && now - _lastWrite < 800) return; // 仅限制相同内容的重复写入
        if (!changed && now - _lastSuccessWrite < 4000) return;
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
        _lastSuccessWrite = 0; // 放行边沿强制落盘，保证计时终点与磁盘快照一致
        Write(snapshot);
    }

    public static void Clear()
    {
        try { if (File.Exists(AppConfig.PresencePath)) File.Delete(AppConfig.PresencePath); }
        catch { }
    }
}
