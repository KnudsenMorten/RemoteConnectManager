using System;
using System.ComponentModel;
using System.Diagnostics;

namespace Rcm.App;

/// <summary>Who makes RCM and who to ask. Invardia's rule: support by mail for Pro, GitHub for Community.</summary>
internal static class Contact
{
    private const string Address = "support@invardia.com", GitHub = "github.com/KnudsenMorten/RemoteConnectManager";
    public const string Website = "https://invardia.com";

    /// <summary>Where to ask, as the user reads it.</summary>
    public static string Support => Edition.IsPro ? Address : GitHub;

    /// <summary>A new mail with the version in the subject, or the questions on GitHub. Nothing else from RCM goes into it.</summary>
    public static string SupportLink => Edition.IsPro
        ? $"mailto:{Address}?subject={Uri.EscapeDataString("RCM Pro " + MainWindow.VersionText.ToLowerInvariant())}" : $"https://{GitHub}/issues";

    /// <summary>Opens the browser or the mail program.</summary>
    public static void Open(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeMailto)) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { /* No program for it on this PC. The address can still be read. */ }
    }
}
