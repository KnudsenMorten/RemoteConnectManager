using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using Windows.Security.Credentials.UI;

namespace Rcm.App;

internal static class WindowsSecurity
{
    /// <summary>Asks for Windows Hello. Anything but a clear yes counts as no.</summary>
    public static async Task<bool> ConfirmAsync(IntPtr window, string message)
    {
        try { return await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window, message) == UserConsentVerificationResult.Verified; }
        catch (Exception) { return false; } // Windows Hello isn't available on this PC.
    }

    /// <summary>
    /// Passwords are readable in memory while RCM is unlocked. Other programs of the same user may normally read that,
    /// so take the right away. They may still see that RCM runs, wait for it and end it. An administrator can get around it.
    /// </summary>
    public static void ProtectMemory()
    {
        // Error reports must not contain the memory either.
        _ = WerSetFlags(1);
        // OW is the owner, who could otherwise change these rights back. SY is Windows itself, including Defender.
        const string few = "0x101001";
        var rights = new RawSecurityDescriptor($"D:P(A;;{few};;;OW)(A;;{few};;;{WindowsIdentity.GetCurrent().User})(A;;0x1FFFFF;;;SY)");
        var bytes = new byte[rights.BinaryLength];
        rights.GetBinaryForm(bytes, 0);
        if (!SetKernelObjectSecurity(GetCurrentProcess(), 4, bytes)) throw new Win32Exception();
    }

    /// <summary>For the automatic check: may a program of this user do this with RCM?</summary>
    internal static bool CanOpen(uint access)
    {
        var handle = OpenProcess(access, false, Environment.ProcessId);
        if (handle != IntPtr.Zero) CloseHandle(handle);
        return handle != IntPtr.Zero;
    }

    /// <summary>Gives memory that is no longer used back to Windows, which clears it before anyone else gets it.</summary>
    public static void ReleaseMemory() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);

    [DllImport("kernel32.dll")]
    private static extern int WerSetFlags(uint flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKernelObjectSecurity(IntPtr handle, int information, byte[] descriptor);

    /// <summary>Time since the keyboard or mouse was last used, also inside a session.</summary>
    public static TimeSpan IdleTime()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size; public uint Time; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput info);
}
