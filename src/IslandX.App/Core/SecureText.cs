using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace IslandX.Core;

/// <summary>
/// 用 DPAPI（CurrentUser 作用域）加解密落盘的敏感文本，比如剪贴板历史。
///
/// 直接 P/Invoke crypt32 的 CryptProtectData / CryptUnprotectData，
/// 而不是引用 System.Security.Cryptography.ProtectedData 包：效果相同，但不必改 csproj 加依赖。
/// 密文只有同一 Windows 用户能解开；换机器 / 换用户后解密失败属预期，调用方应丢弃该条。
/// </summary>
internal static partial class SecureText
{
    /// <summary>密文前缀：用来区分新格式与旧版明文条目（向下兼容）。</summary>
    public const string Prefix = "dpapi:v1:";

    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    // 附加熵：防止别的程序拿同一用户的 DPAPI 随手解开我们的文件
    private static readonly byte[] Entropy = "IslandX.Shelf.v1"u8.ToArray();

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint cbData;
        public IntPtr pbData;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(
        ref DataBlob pDataIn, IntPtr szDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DataBlob pDataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(
        ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DataBlob pDataOut);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr hMem);

    /// <summary>该字符串是否为本类产出的密文。</summary>
    public static bool IsProtected(string? value) =>
        value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>加密为带前缀的 Base64 字符串。失败抛 <see cref="CryptographicException"/>。</summary>
    public static string Protect(string plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        var bytes = Encoding.UTF8.GetBytes(plain);
        try
        {
            return Prefix + Convert.ToBase64String(Transform(bytes, protect: true));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>解开 <see cref="Protect"/> 的结果；格式不对或解密失败返回 false。</summary>
    public static bool TryUnprotect(string value, out string plain)
    {
        plain = "";
        if (!IsProtected(value)) return false;

        byte[] cipher;
        try
        {
            cipher = Convert.FromBase64String(value[Prefix.Length..]);
        }
        catch (FormatException)
        {
            return false;
        }

        byte[]? bytes = null;
        try
        {
            bytes = Transform(cipher, protect: false);
            plain = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static unsafe byte[] Transform(byte[] input, bool protect)
    {
        fixed (byte* pIn = input)
        fixed (byte* pEntropy = Entropy)
        {
            var inBlob = new DataBlob { cbData = (uint)input.Length, pbData = (IntPtr)pIn };
            var entropyBlob = new DataBlob { cbData = (uint)Entropy.Length, pbData = (IntPtr)pEntropy };
            DataBlob outBlob;

            var ok = protect
                ? CryptProtectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN, out outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN, out outBlob);

            if (!ok)
                throw new CryptographicException(Marshal.GetLastPInvokeError());

            try
            {
                var result = new byte[outBlob.cbData];
                if (outBlob.cbData > 0)
                    Marshal.Copy(outBlob.pbData, result, 0, (int)outBlob.cbData);
                return result;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero)
                {
                    // 明文缓冲区先清零再释放
                    if (!protect && outBlob.cbData > 0)
                        new Span<byte>((void*)outBlob.pbData, (int)outBlob.cbData).Clear();
                    LocalFree(outBlob.pbData);
                }
            }
        }
    }
}
