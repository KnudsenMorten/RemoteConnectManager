using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Rcm.App;

/// <summary>Asks Windows whether a program file has a valid signature.</summary>
internal static class FileSignature
{
    /// <summary>The publisher's name, or null when the file isn't signed, was changed, or isn't trusted by Windows.</summary>
    public static string? SignedBy(string path)
    {
        if (Verify(path) != 0) return null;
        try
        {
#pragma warning disable SYSLIB0057 // The replacement can't read the signature of a program file.
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return certificate.GetNameInfo(X509NameType.SimpleName, false);
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>True only when the file has no signature at all, not when it has a bad one.</summary>
    public static bool IsUnsigned(string path) => Verify(path) == unchecked((int)0x800B0100);

    private static int Verify(string path)
    {
        var file = new FileInfo { Size = Marshal.SizeOf<FileInfo>(), Path = path };
        var fileMemory = Marshal.AllocHGlobal(file.Size);
        try
        {
            Marshal.StructureToPtr(file, fileMemory, false);
            // No window, check the whole chain for withdrawn certificates, and the file is on disk.
            var data = new TrustData { Size = Marshal.SizeOf<TrustData>(), Ui = 2, Revocation = 1, Choice = 1, File = fileMemory, StateAction = 1, Flags = 0x80 };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            data.StateAction = 2;
            _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            return result;
        }
        finally { Marshal.DestroyStructure<FileInfo>(fileMemory); Marshal.FreeHGlobal(fileMemory); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo { public int Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle; public IntPtr KnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size; public IntPtr PolicyData; public IntPtr SipData; public uint Ui; public uint Revocation; public uint Choice; public IntPtr File;
        public uint StateAction; public IntPtr State; public IntPtr Url; public uint Flags; public uint Context; public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
