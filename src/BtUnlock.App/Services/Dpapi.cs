using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace BtUnlock.Services;

/// <summary>
/// DPAPI 机器范围加密，与原生凭据提供程序共享同一格式：
/// 明文为 UTF-8 JSON，密文直接写入文件，LogonUI 侧用 CryptUnprotectData(CRYPTPROTECT_LOCAL_MACHINE) 解密。
/// </summary>
public static class Dpapi
{
    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;
    private const uint CRYPTPROTECT_LOCAL_MACHINE = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public uint cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        [MarshalAs(UnmanagedType.LPWStr)] string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        [MarshalAs(UnmanagedType.LPWStr)] out string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static byte[] ProtectUtf8(string plainText)
    {
        var bytes = Encoding.UTF8.GetBytes(plainText);
        var inp = new DATA_BLOB { cbData = (uint)bytes.Length, pbData = Marshal.AllocHGlobal(bytes.Length) };
        var empty = new DATA_BLOB();
        Marshal.Copy(bytes, 0, inp.pbData, bytes.Length);
        try
        {
            if (!CryptProtectData(ref inp, "BtUnlock", ref empty, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_LOCAL_MACHINE | CRYPTPROTECT_UI_FORBIDDEN, out var output))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, (int)output.cbData);
                return result;
            }
            finally { LocalFree(output.pbData); }
        }
        finally { Marshal.FreeHGlobal(inp.pbData); }
    }

    public static string UnprotectUtf8(byte[] cipher)
    {
        var inp = new DATA_BLOB { cbData = (uint)cipher.Length, pbData = Marshal.AllocHGlobal(cipher.Length) };
        var empty = new DATA_BLOB();
        Marshal.Copy(cipher, 0, inp.pbData, cipher.Length);
        try
        {
            if (!CryptUnprotectData(ref inp, out _, ref empty, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_LOCAL_MACHINE | CRYPTPROTECT_UI_FORBIDDEN, out var output))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var bytes = new byte[output.cbData];
                Marshal.Copy(output.pbData, bytes, 0, (int)output.cbData);
                return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
            }
            finally { LocalFree(output.pbData); }
        }
        finally { Marshal.FreeHGlobal(inp.pbData); }
    }

    public static void WriteProtectedJson(string path, object obj)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(obj);
        var bytes = ProtectUtf8(json);
        // 先写临时文件再替换：无论当前写入者是 SYSTEM（后台监控）还是普通用户（客户端），
        // 都能覆盖对方上次写入的文件，权限沿用数据目录的继承 ACL。
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        try
        {
            File.Move(tmp, path, true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    public static T? ReadProtectedJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(UnprotectUtf8(File.ReadAllBytes(path))); }
        catch { return null; }
    }
}
