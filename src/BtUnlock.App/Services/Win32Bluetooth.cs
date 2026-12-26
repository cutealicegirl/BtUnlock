using System.Runtime.InteropServices;
using System.Text;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>Win32 蓝牙 API 封装：枚举已配对设备、查询连接状态、主动触发重连、经典蓝牙查询。</summary>
public static class Win32Bluetooth
{
    private const string BthProps = "bthprops.cpl";
    private const string Ws2 = "ws2_32.dll";
    private const int NS_BTH = 16;
    private const int LUP_CONTAINERS = 0x0002;
    private const int LUP_RETURN_NAME = 0x0010;
    private const int LUP_RETURN_ADDR = 0x0100;
    private const int LUP_RETURN_BLOB = 0x0200;
    private const int LUP_FLUSHCACHE = 0x2000;
    private const int WSAEFAULT = 10014;
    private const int WSAENOMORE = 10102;
    private const int WSA_E_NO_MORE = 10110;
    private const uint BTHNS_RESULT_DEVICE_CONNECTED = 0x00000100;
    private const uint BTHNS_RESULT_DEVICE_REMEMBERED = 0x00000200;
    private const uint BTHNS_RESULT_DEVICE_AUTHENTICATED = 0x00000400;

    private static readonly Guid GuidPanu = new("00001115-0000-1000-8000-00805F9B34FB");
    private static readonly Guid GuidNil = Guid.Empty;
    private static bool _wsaStarted;

    // 注意：字段顺序必须与 Windows SDK bluetoothapis.h 中的 BLUETOOTH_DEVICE_INFO 完全一致，
    // szName 位于结构体末尾（曾误放在 Address 之后，导致 fConnected/fRemembered 读到错位垃圾值）
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_FIND_RADIO_PARAMS
    {
        public uint dwSize;
    }

    // _WIN64 的 WSADATA 中 iMaxSockets / iMaxUdpDg / lpVendorInfo 位于 szDescription 之前；
    // 顺序按 x64 Windows SDK winsock2.h 排列，总长 408 字节，与 WSAStartup 写入长度一致
    [StructLayout(LayoutKind.Sequential)]
    private struct WSADATA
    {
        public ushort wVersion, wHighVersion;
        public ushort iMaxSockets, iMaxUdpDg;
        public IntPtr lpVendorInfo;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string szDescription;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] public string szSystemStatus;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLOB
    {
        public uint cbSize;
        public IntPtr pBlobData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WSAQUERYSET
    {
        public uint dwSize;
        public IntPtr lpszServiceInstanceName;
        public IntPtr lpServiceClassId;
        public IntPtr lpVersion;
        public IntPtr lpszComment;
        public uint dwNameSpace;
        public IntPtr lpNSProviderId;
        public IntPtr lpszContext;
        public uint dwNumberOfProtocols;
        public IntPtr lpafpProtocols;
        public IntPtr lpszQueryString;
        public uint dwNumberOfCsAddrs;
        public IntPtr lpcsaBuffer;
        public uint dwOutputFlags;
        public IntPtr lpBlob;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CSADDR_INFO
    {
        public SOCKET_ADDRESS LocalAddr;
        public SOCKET_ADDRESS RemoteAddr;
        public int iSocketType;
        public int iProtocol;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SOCKET_ADDRESS
    {
        public IntPtr lpSockaddr;
        public int iSockaddrLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SOCKADDR_BTH
    {
        public ushort addressFamily;
        public ulong btAddr;
        public Guid serviceClassId;
        public uint port;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BTH_DEVICE_INFO
    {
        public uint flags;
        public ulong address;
        public uint cod;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 248)] public byte[] name;
    }

    [DllImport(BthProps, SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport(BthProps, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport(BthProps, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport(BthProps, SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out IntPtr phRadio);

    [DllImport(BthProps, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothIsConnectable(IntPtr hRadio);

    [DllImport(BthProps, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(IntPtr hFind);

    [DllImport(BthProps, SetLastError = true)]
    private static extern uint BluetoothGetDeviceInfo(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport(BthProps, SetLastError = true)]
    private static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref Guid pGuidService, uint dwServiceFlags);

    [DllImport(BthProps, SetLastError = true)]
    private static extern uint BluetoothAuthenticateDeviceEx(
        IntPtr hwndParent, IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdiIn,
        IntPtr pbtOOBData, uint authenticationRequirement);

    // WSAStartup 无 A/W 变体，固定原名避免按 CharSet 探测 WSAStartupW
    [DllImport(Ws2, ExactSpelling = true, SetLastError = true)]
    private static extern int WSAStartup(ushort wVersionRequested, out WSADATA lpWSAData);

    [DllImport(Ws2, SetLastError = true)]
    private static extern int WSACleanup();

    [DllImport(Ws2, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int WSALookupServiceBegin(ref WSAQUERYSET pqsRestrictions, int dwControlFlags, out IntPtr phLookup);

    [DllImport(Ws2, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int WSALookupServiceNext(IntPtr hLookup, int dwControlFlags, ref uint lpdwBufferLength, IntPtr pqsResults);

    [DllImport(Ws2, SetLastError = true)]
    private static extern int WSALookupServiceEnd(IntPtr hLookup);

    private static IntPtr OpenFirstRadio()
    {
        var rp = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
        var find = BluetoothFindFirstRadio(ref rp, out var hRadio);
        if (find != IntPtr.Zero) BluetoothFindRadioClose(find);
        return hRadio;
    }

    /// <summary>
    /// 本机蓝牙无线电是否真实可用（适配器存在且已开启）。
    /// 关闭蓝牙、飞行模式或无适配器时 BluetoothFindFirstRadio 返回 NULL；此时 Windows 蓝牙栈
    /// 仍可能从注册表缓存返回「已配对 / 已连接」的设备信息与 WinRT 缓存服务列表，
    /// 这些缓存绝不能被当作手机在场的证据。
    /// </summary>
    public static bool IsRadioAvailable()
    {
        var hRadio = OpenFirstRadio();
        if (hRadio == IntPtr.Zero) return false;
        try
        {
            // BluetoothFindFirstRadio 只证明适配器对象存在；软关闭蓝牙 / 飞行模式时
            // radio 设备对象可能仍可枚举，必须再用可连接性确认无线电确实开启
            return BluetoothIsConnectable(hRadio);
        }
        catch
        {
            // API 缺失或异常时沿用「句柄存在」的判断，避免因探测失败被误判为
            // 蓝牙不可用而彻底无法解锁
            return true;
        }
        finally { CloseHandle(hRadio); }
    }

    public static string FormatMac(ulong address)
    {
        var b = BitConverter.GetBytes(address);
        // BLUETOOTH_ADDRESS 为小端字节序
        return string.Join(":", b.Take(6).Reverse().Select(x => x.ToString("X2")));
    }

    public static ulong ParseMac(string mac)
    {
        var hex = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return 0;
        var bytes = Enumerable.Range(0, 6).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).Reverse().ToArray();
        return BitConverter.ToUInt64(bytes.Concat(new byte[2]).ToArray(), 0);
    }

    /// <summary>枚举本机已配对/已记住的蓝牙设备（含 fConnected 实时状态）。</summary>
    public static List<DiscoveredDevice> GetPairedDevices()
    {
        var list = new List<DiscoveredDevice>();
        var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = true,
            fReturnRemembered = true,
            fReturnUnknown = false,
            fReturnConnected = true,
            fIssueInquiry = false,
            cTimeoutMultiplier = 1
        };
        var info = NewDeviceInfo();
        var hFind = BluetoothFindFirstDevice(ref sp, ref info);
        if (hFind == IntPtr.Zero) return list;
        try
        {
            do
            {
                list.Add(ToDevice(info, "已配对"));
            } while (BluetoothFindNextDevice(hFind, ref info));
        }
        finally { BluetoothFindDeviceClose(hFind); }
        return list;
    }

    /// <summary>刷新指定已配对设备的实时连接状态。</summary>
    public static (bool Connected, string Name)? RefreshDevice(ulong address)
    {
        var hRadio = OpenFirstRadio();
        if (hRadio == IntPtr.Zero) return null;
        try
        {
            var info = NewDeviceInfo();
            info.Address = address;
            var err = BluetoothGetDeviceInfo(hRadio, ref info);
            if (err != 0) return null;
            return (info.fConnected, info.szName);
        }
        finally { CloseHandle(hRadio); }
    }

    /// <summary>
    /// 启用或禁用指定已配对设备的 PANU 服务：禁用会强制断开该设备的 PAN 链路（锁屏保持期使用），
    /// 启用允许 Windows 重新建立连接。仅作用于授权设备，不改动配对关系与系统蓝牙开关。
    /// </summary>
    public static string SetPanServiceState(ulong address, bool enabled)
    {
        var hRadio = OpenFirstRadio();
        if (hRadio == IntPtr.Zero) return "未找到蓝牙适配器";
        try
        {
            var info = NewDeviceInfo();
            info.Address = address;
            var err = BluetoothGetDeviceInfo(hRadio, ref info);
            if (err != 0) return $"查询设备失败（Win32 {err}）";
            Guid panu = GuidPanu;
            uint flags = enabled ? 1u : 0u; // BLUETOOTH_SERVICE_ENABLE / BLUETOOTH_SERVICE_DISABLE
            var setErr = BluetoothSetServiceState(hRadio, ref info, ref panu, flags);
            return setErr == 0
                ? (enabled ? "已恢复 PANU 服务" : "已强制断开 PANU 服务")
                : $"设置服务状态返回 Win32 {setErr}";
        }
        finally { CloseHandle(hRadio); }
    }

    /// <summary>
    /// 触发 Windows 与已配对设备重建链路（BluetoothAuthenticateDeviceEx 副作用）。
    /// 对音频/HID/PAN 服务挂载均有机会唤起连接，不会弹出 UI（hwndParent = NULL）。
    /// </summary>
    public static string TriggerReconnect(ulong address, string name)
    {
        var hRadio = OpenFirstRadio();
        if (hRadio == IntPtr.Zero) return "未找到蓝牙适配器";
        try
        {
            var info = NewDeviceInfo();
            info.Address = address;
            var err = BluetoothGetDeviceInfo(hRadio, ref info);
            if (err != 0) return $"查询设备失败（Win32 {err}）";

            // 先重置 PANU 服务挂载状态（禁用→启用），再触发认证重建链路
            Guid panu = GuidPanu;
            BluetoothSetServiceState(hRadio, ref info, ref panu, 0);
            BluetoothSetServiceState(hRadio, ref info, ref panu, 1);

            var authErr = BluetoothAuthenticateDeviceEx(IntPtr.Zero, hRadio, ref info, IntPtr.Zero, 1);
            return authErr == 0 ? "已发送重连触发" : $"重连触发返回 Win32 {authErr}";
        }
        finally { CloseHandle(hRadio); }
    }

    /// <summary>经典蓝牙查询：扫描附近可被发现的设备（地址 + 名称 + 配对/连接标志）。</summary>
    public static List<DiscoveredDevice> InquiryNearby(byte timeoutMultiplier = 2)
    {
        var result = new List<DiscoveredDevice>();
        if (!_wsaStarted)
        {
            WSAStartup(0x0202, out _);
            _wsaStarted = true;
        }
        var q = new WSAQUERYSET
        {
            dwSize = (uint)Marshal.SizeOf<WSAQUERYSET>(),
            dwNameSpace = NS_BTH
        };
        var err = WSALookupServiceBegin(ref q, LUP_CONTAINERS | LUP_FLUSHCACHE, out var hLookup);
        if (err != 0) return result;

        var bufferSize = 4096u;
        var buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            while (true)
            {
                uint len = bufferSize;
                int ret = WSALookupServiceNext(hLookup, LUP_RETURN_NAME | LUP_RETURN_ADDR | LUP_RETURN_BLOB, ref len, buffer);
                if (ret != 0)
                {
                    int last = Marshal.GetLastWin32Error();
                    if (last == WSAEFAULT && len > bufferSize)
                    {
                        bufferSize = len + 1024;
                        Marshal.FreeHGlobal(buffer);
                        buffer = Marshal.AllocHGlobal((int)bufferSize);
                        continue;
                    }
                    break; // WSA_E_NO_MORE / 其他
                }
                var qs = Marshal.PtrToStructure<WSAQUERYSET>(buffer);
                ulong addr = 0;
                if (qs.lpcsaBuffer != IntPtr.Zero)
                {
                    var csa = Marshal.PtrToStructure<CSADDR_INFO>(qs.lpcsaBuffer);
                    if (csa.LocalAddr.lpSockaddr != IntPtr.Zero)
                        addr = Marshal.PtrToStructure<SOCKADDR_BTH>(csa.LocalAddr.lpSockaddr).btAddr;
                }
                uint flags = 0;
                uint cod = 0;
                if (qs.lpBlob != IntPtr.Zero)
                {
                    var blob = Marshal.PtrToStructure<BLOB>(qs.lpBlob);
                    if (blob.pBlobData != IntPtr.Zero && blob.cbSize >= Marshal.SizeOf<BTH_DEVICE_INFO>())
                    {
                        var dev = Marshal.PtrToStructure<BTH_DEVICE_INFO>(blob.pBlobData);
                        flags = dev.flags;
                        cod = dev.cod;
                        if (addr == 0) addr = dev.address;
                    }
                }
                if (addr == 0) continue;
                string name = "";
                if (qs.lpszServiceInstanceName != IntPtr.Zero)
                    name = Marshal.PtrToStringUni(qs.lpszServiceInstanceName) ?? "";
                result.Add(new DiscoveredDevice
                {
                    Mac = FormatMac(addr),
                    BluetoothAddress = addr,
                    Name = name,
                    Paired = (flags & (BTHNS_RESULT_DEVICE_REMEMBERED | BTHNS_RESULT_DEVICE_AUTHENTICATED)) != 0,
                    Connected = (flags & BTHNS_RESULT_DEVICE_CONNECTED) != 0,
                    ClassOfDevice = cod,
                    Source = "蓝牙查询",
                    Rssi = -127
                });
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            WSALookupServiceEnd(hLookup);
        }
        return result;
    }

    private static BLUETOOTH_DEVICE_INFO NewDeviceInfo() =>
        new() { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };

    private static DiscoveredDevice ToDevice(BLUETOOTH_DEVICE_INFO info, string source) => new()
    {
        Mac = FormatMac(info.Address),
        BluetoothAddress = info.Address,
        Name = string.IsNullOrWhiteSpace(info.szName) ? FormatMac(info.Address) : info.szName,
        Paired = info.fRemembered || info.fAuthenticated,
        Connected = info.fConnected,
        ClassOfDevice = info.ulClassofDevice,
        Source = source
    };

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
