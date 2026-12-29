using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;

namespace MoadianDesk.App;

/// <summary>Stores the Kilo token encrypted with Windows DPAPI for the current Windows user.</summary>
internal static class KiloApiKeyStore
{
    private const int CryptProtectUiForbidden = 0x1;
    private static readonly string KeyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MoadianDesk", "Secure", "kilo-api-key.bin");

    public static bool HasKey => File.Exists(KeyPath);

    public static void Save(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("کلید API خالی است.", nameof(apiKey));

        var plain = System.Text.Encoding.UTF8.GetBytes(apiKey.Trim());
        var encrypted = Protect(plain);
        var directory = Path.GetDirectoryName(KeyPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = KeyPath + ".tmp";
        File.WriteAllBytes(temporaryPath, encrypted);
        File.Move(temporaryPath, KeyPath, overwrite: true);
        CryptographicOperations.ZeroMemory(plain);
    }

    public static string? Read()
    {
        if (!File.Exists(KeyPath)) return null;
        var encrypted = File.ReadAllBytes(KeyPath);
        var plain = Unprotect(encrypted);
        try { return System.Text.Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public static void Delete()
    {
        if (File.Exists(KeyPath)) File.Delete(KeyPath);
    }

    private static byte[] Protect(byte[] data) => Transform(data, protect: true);
    private static byte[] Unprotect(byte[] data) => Transform(data, protect: false);

    private static byte[] Transform(byte[] data, bool protect)
    {
        var inputPointer = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, inputPointer, data.Length);
            var input = new DataBlob { Length = data.Length, Data = inputPointer };
            DataBlob output;
            var success = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);
            if (!success) throw new SecurityException("رمزگذاری/رمزگشایی امن کلید API توسط Windows انجام نشد.");

            try
            {
                var result = new byte[output.Length];
                Marshal.Copy(output.Data, result, 0, output.Length);
                return result;
            }
            finally { if (output.Data != IntPtr.Zero) LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(inputPointer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Length;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn, string? description, IntPtr optionalEntropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, IntPtr optionalEntropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
