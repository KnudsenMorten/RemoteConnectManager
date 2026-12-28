using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Rcm.Core;

namespace Rcm.App;

public partial class MainWindow
{
    private const string EncryptionModel = "https://docs.keeper.io/en/enterprise-guide/keeper-encryption-model";
    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x1B, 0x7A, 0x3D));
    private Popup? _secured;
    private DateTime _lastReachableCheck;

    private async Task CheckReachableAsync()
    {
        if (_store is not { } store || Offline is not null || DateTime.UtcNow - _lastReachableCheck < TimeSpan.FromMinutes(1)) return;
        _lastReachableCheck = DateTime.UtcNow;
        var reachable = await store.IsReachableAsync();
        if (ReferenceEquals(store, _store)) ShowSecured(reachable);
    }

    /// <summary>Green only when Keeper has just answered.</summary>
    private void ShowSecured(bool connected)
    {
        _lastReachableCheck = DateTime.UtcNow;
        if (Offline is { } copy)
        {
            SecuredButton.Content = "●  Offline, copy from " + When(copy.SavedAt);
            SecuredButton.Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x5B, 0x00));
            return;
        }
        SecuredButton.Content = _demo ? "●  Demo, not connected to Keeper" : connected ? "●  Connected to Keeper Security" : "●  Keeper can't be reached";
        SecuredButton.Foreground = connected ? Green : new SolidColorBrush(Color.FromRgb(0xA3, 0x26, 0x2A));
    }

    private void OnKeeper(object sender, RoutedEventArgs e) { if (_store is { } store) OpenMenu(KeeperMenu(store.DataCentre), KeeperButton); }

    /// <summary>Opens Keeper in the browser, in the user's own region. The user signs in there, and RCM passes nothing on.</summary>
    internal ContextMenu KeeperMenu(string dataCentre)
    {
        var menu = new ContextMenu { FontSize = 13, Placement = PlacementMode.Bottom };
        void Add(string text, string page)
        {
            var item = Item(text, () => { Contact.Open($"https://{dataCentre}/{page}/"); return Task.CompletedTask; });
            (item.ToolTip, item.IsEnabled) = ($"https://{dataCentre}/{page}/", dataCentre != "");
            menu.Items.Add(item);
        }
        Add("My vault", "vault");
        Add("Admin Console: users, teams and settings", "console");
        return menu;
    }

    private void OnSecured(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        _secured = new Popup { PlacementTarget = SecuredButton, Placement = PlacementMode.Top, VerticalOffset = -6, StaysOpen = false, AllowsTransparency = true, Child = SecuredPanel(_store, offlineCopy: _offline.IsOnFor(_store)) };
        _secured.IsOpen = true;
    }

    /// <summary>The steps of this sign-in, then what always applies. Say nothing here that Keeper or README.md doesn't say.</summary>
    internal static FrameworkElement SecuredPanel(IVaultStore store, bool versions = true, bool offlineCopy = false)
    {
        var ink = (Brush)Application.Current.FindResource("Ink");
        var quiet = (Brush)Application.Current.FindResource("Quiet");
        var list = new StackPanel { Width = 380 };
        void Heading(string text) => list.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Foreground = ink, Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 16, 0, 2) });
        void Line(string text, bool passed = true)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            row.Children.Add(new TextBlock { Text = passed ? "✓" : "–", Foreground = passed ? Green : quiet, FontWeight = FontWeights.Bold, Width = 20 });
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = quiet });
            list.Children.Add(row);
        }
        var offline = store as OfflineStore;
        Heading(offline is null ? "You signed in with" : "You opened the copy with");
        foreach (var step in store.PassedSteps) Line(step);
        if (offline is not null) Line("Keeper wasn't asked, so there was no second factor", false);
        else if (store.PassedSteps.All(s => s is "Master password" or "Windows Hello passkey" or "This PC was approved")) Line("Keeper didn't ask for a second factor this time", false);

        Heading("Your vault in Keeper");
        if (offline is not null) Line("Not connected", false);
        else if (store.DataCentre != "") Line("Connected to " + store.DataCentre);
        Line("Encrypted and decrypted on your PC. Keeper can't read it");
        Line("Every record has its own AES-256 key");
        Line("Sent through TLS, with another layer of AES-256 inside");

        Heading("In RCM");
        Line("RCM never shows or logs a password");
        if (offline is null && !offlineCopy) Line("No passwords are saved on this PC");
        else Line("Work offline is on: an encrypted copy with passwords is on this PC. Only your master password opens it");
        Line("RCM closes its memory to other ordinary programs");
        Line("Locks after 15 minutes without use, and when Windows locks");

        Heading("Built with");
        void Module(string name, string address, string what)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = quiet, Margin = new Thickness(0, 4, 0, 0) };
            text.Inlines.Add(Link(name, address));
            text.Inlines.Add(new Run(": " + what));
            list.Children.Add(text);
        }
        Module("Keeper's own .NET SDK" + (versions ? " " + VersionOf(typeof(KeeperSecurity.Authentication.IAuthentication)) : ""), "https://github.com/Keeper-Security/keeper-sdk-dotnet", "sign-in, encryption and storage");
        Module("Microsoft Remote Desktop", "https://learn.microsoft.com/windows/win32/termserv/remote-desktop-activex-control", "RDP, with the control built into Windows");
        Module("SSH.NET" + (versions ? " " + VersionOf(typeof(Renci.SshNet.SshClient)) : ""), "https://github.com/sshnet/SSH.NET", "SSH, open source");
        Module("xterm.js", "https://github.com/xtermjs/xterm.js", "the SSH screen, open source");
        Module("Microsoft WebView2", "https://learn.microsoft.com/microsoft-edge/webview2/", "shows the SSH screen");

        list.Children.Add(new TextBlock { Margin = new Thickness(0, 16, 0, 0), Inlines = { Link("Read about Keeper's encryption", EncryptionModel) } });
        return new Border { Background = Brushes.White, BorderBrush = (Brush)Application.Current.FindResource("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(20, 16, 20, 18), Child = list };
    }

    /// <summary>Read from the file in use, so it can't be out of date.</summary>
    private static string VersionOf(Type type) => FileVersionInfo.GetVersionInfo(type.Assembly.Location) is var v ? $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}" : "";

    private static Hyperlink Link(string text, string address)
    {
        var link = new Hyperlink(new Run(text)) { NavigateUri = new Uri(address) };
        link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        return link;
    }
}