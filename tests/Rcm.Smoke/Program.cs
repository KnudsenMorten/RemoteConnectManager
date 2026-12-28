using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rcm.App;
using Rcm.App.Sessions;
using KeeperSecurity.Authentication;
using KeeperSecurity.Configuration;
using Rcm.Core;
using Rcm.Keeper;

/// <summary>Runs the real app on a Windows build machine: screens, RDP control, and sessions against the machine itself.</summary>
internal static partial class Program
{
    private static int _failed;
    private static string _out = "";

    private const uint ReadMemory = 0x10;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int x, int y, uint data, nuint extra);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 4)]
    private struct Privilege { public int Count; public long Id; public int Attributes; }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long id);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref Privilege change, int size, out Privilege before, out int needed);

    /// <summary>Returns whether this program had the right switched on.</summary>
    private static bool DropDebugRight()
    {
        var change = new Privilege { Count = 1 };
        if (!OpenProcessToken(new IntPtr(-1), 0x28, out var token) || !LookupPrivilegeValueW(null, "SeDebugPrivilege", out change.Id)
            || !AdjustTokenPrivileges(token, false, ref change, 16, out var before, out _)) throw new System.ComponentModel.Win32Exception();
        return before.Count == 1 && (before.Attributes & 2) != 0;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        _out = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(_out);
        App.IsAutomaticCheck = true;
        // Nobody uses the build machine, and RCM locks after 15 minutes without the keyboard or mouse.
        var idle = WindowsSecurity.IdleTime();
        mouse_event(1, 0, 0, 0, 0);
        System.Threading.Thread.Sleep(200);
        Console.WriteLine($"      Idle for {idle.TotalMinutes:0.0} minutes, now {WindowsSecurity.IdleTime().TotalMinutes:0.0}");
        // First, so the sessions below also show that RDP and the terminal work with it.
        // An administrator's debug right gets around it, so test as a program without that right.
        var hadDebugRight = DropDebugRight();
        var openBefore = WindowsSecurity.CanOpen(ReadMemory);
        WindowsSecurity.ProtectMemory();
        // Nobody is here to answer a window that waits, so take a picture and stop.
        // GitHub's manual run can repeat the real session, to find something that only happens now and then.
        var rounds = int.TryParse(Environment.GetEnvironmentVariable("SMOKE_ROUNDS"), out var asked) ? Math.Clamp(asked, 1, 30) : 1;
        new System.Threading.Thread(() => { System.Threading.Thread.Sleep(TimeSpan.FromMinutes(11 + 4 * (rounds - 1))); ReportHang(); }) { IsBackground = true }.Start();
        var app = new App();
        app.InitializeComponent();
        // The window's thread must always answer. The user would see a window that is frozen.
        new System.Threading.Thread(() =>
        {
            try { while (app.Dispatcher.InvokeAsync(() => { }).Task.Wait(TimeSpan.FromSeconds(40))) System.Threading.Thread.Sleep(2000); }
            catch (AggregateException) when (app.Dispatcher.HasShutdownStarted) { return; }
            ReportHang();
        }) { IsBackground = true }.Start();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // RCM ends itself right after this.
        app.Exit += (_, e) =>
        {
            Console.WriteLine($"      RCM ended {_ended.Elapsed.TotalSeconds:0.0} seconds after its window was closed");
            if (!_ended.IsRunning || _ended.Elapsed.TotalSeconds >= 5) { _failed++; Console.WriteLine("FAIL  RCM ended without its sessions being disconnected"); }
            e.ApplicationExitCode = _failed == 0 ? 0 : 1;
        };
        app.Dispatcher.BeginInvoke(async () =>
        {
            if (args.Contains("--close-rcm"))
            {
                await Check("RCM is closed with two sessions open", () => SeveralSessionsAsync(Environment.GetEnvironmentVariable("SMOKE_USER")!, Environment.GetEnvironmentVariable("SMOKE_PASSWORD")!, true));
                if (_failed > 0) Environment.Exit(1);
                return;
            }
            await Check("Memory: other programs can't read it", () =>
            {
                Console.WriteLine($"      Debug right was on: {hadDebugRight}");
                Require(openBefore, "Without the protection it must be readable, or this check proves nothing");
                foreach (var (name, access) in new[] { ("read", ReadMemory), ("write", 0x20u), ("start a thread in", 0x2u), ("copy handles from", 0x40u), ("change the rights of", 0x40000u) })
                    Require(!WindowsSecurity.CanOpen(access), $"Another program can {name} RCM");
                Require(WindowsSecurity.CanOpen(0x1000), "Windows must still see that RCM runs");
                return Task.CompletedTask;
            });
            await Check("App in demo mode", ScreensAsync);
            await Check("Pictures for the website", PicturesAsync);
            await Check("Dialogs", DialogsAsync);
            await Check("Help: what's new, documentation, word list and support", HelpAsync);
            await Check("Second factor: asks for the right code", SecondFactorAsync);
            await Check("New PC: approved with the email from Keeper", NewPcAsync);
            await Check("Passkey: Keeper is told that the sign-in continues after it", PasskeyAsync);
            await Check("Email: remembered before the sign-in is completed", RememberEmailAsync);
            await Check("Favorites and sync", FavoritesAsync);
            await Check("Room: the list hides itself, full screen and screen size", ViewAsync);
            await Check("Work offline: the copy opens with the master password and can only be used", OfflineAsync);
            var pro = new List<(string Name, Func<Task> Action)>();
            AddPro(pro);
            Require(Edition.IsPro == pro.Count > 0, "The edition must be the one that was built");
            foreach (var (name, action) in pro) await Check(name, action);
            await Check("Update: finds, lists and installs a new version", UpdateAsync);
            await Check("New PC: asks for region and email, then the sign-in", WizardAsync);
            await Check("Update from the website: only the file in the signed list is started", WebUpdateAsync);
            await Check("RDP control settings", RdpSettingsAsync);
            var (user, password) = (Environment.GetEnvironmentVariable("SMOKE_USER"), Environment.GetEnvironmentVariable("SMOKE_PASSWORD"));
            if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(password))
            {
                for (var round = 1; round <= rounds; round++)
                {
                    if (round > 1) SignOut(user);
                    await Check("RDP session: sign in and resize" + (rounds > 1 ? $", round {round}" : ""), () => RdpSessionAsync(user, password));
                }
                for (var round = 1; round <= rounds; round++)
                    await Check("Several sessions: lock, reconnect and close" + (rounds > 1 ? $", round {round}" : ""), () => SeveralSessionsAsync(user, password, false));
                await Check("RDP session: wrong password stops without a prompt", () => RdpWrongPasswordAsync(user));
                await Check("SSH session: sign in, run a command and resize", () => SshSessionAsync(user, password));
                await Check("Pictures of real sessions for the website", () => RealPicturesAsync(user, password));
                await Check("SSH session: changed host key is refused", () => SshChangedKeyAsync(user, password));
                // Last, because RCM ends here.
                await Check("RCM is closed with two sessions open", () => SeveralSessionsAsync(user, password, true));
                if (_failed == 0) return;
            }
            Console.Out.Flush();
            Environment.Exit(_failed == 0 ? 0 : 1);
        });
        // Run without App.OnStartup, which would open the normal window.
        Dispatcher.Run();
        return _failed == 0 ? 0 : 1;
    }

    /// <summary>The checks of Pro. Community has none.</summary>
    static partial void AddPro(List<(string Name, Func<Task> Action)> checks);

    private static async Task Check(string name, Func<Task> action)
    {
        // RCM locks after 15 minutes without the mouse.
        mouse_event(1, 0, 0, 0, 0);
        _at = "";
        try { await action().WaitAsync(TimeSpan.FromSeconds(240)); Console.WriteLine("OK    " + name); }
        catch (Exception e)
        {
            _failed++;
            Console.WriteLine($"FAIL  {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            Console.WriteLine($"      Last step: {_at}. Open windows: {string.Join(", ", Application.Current.Windows.Cast<Window>().Where(w => w.IsVisible).Select(w => w.Title))}");
            SaveScreen("failed-" + _failed);
        }
    }

    private static volatile string _at = "";

    /// <summary>Says where the window's thread stands. Exit would wait for that thread, so the check is killed.</summary>
    private static void ReportHang()
    {
        Console.WriteLine($"FAIL  The check hangs. Last step: {_at}");
        Console.Out.Flush();
        Task.Run(() => SaveScreen("hang")).Wait(10000);
        try { using var stack = Process.Start(new ProcessStartInfo("dotnet-stack", $"report -p {Environment.ProcessId}") { UseShellExecute = false }); stack?.WaitForExit(40000); }
        catch (System.ComponentModel.Win32Exception) { Console.WriteLine("      dotnet-stack isn't installed, so there is no more to show"); }
        Process.GetCurrentProcess().Kill();
    }

    private static async Task WaitFor(Func<bool> condition, string what, int seconds = 45)
    {
        var watch = Stopwatch.StartNew();
        while (!condition()) { if (watch.Elapsed.TotalSeconds > seconds) throw new TimeoutException(what); await Task.Delay(100); }
    }

    private static void Require(bool condition, string what) { if (!condition) throw new InvalidOperationException(what); }

    /// <param name="sharp">Twice as many pixels, for the website.</param>
    private static void Save(FrameworkElement element, string name, bool sharp = false)
    {
        element.UpdateLayout();
        var scale = sharp ? 2 : 1;
        var image = new RenderTargetBitmap(Math.Max(1, (int)(element.ActualWidth * scale)), Math.Max(1, (int)(element.ActualHeight * scale)), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(element);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var file = File.Create(Path.Combine(_out, name + ".png"));
        encoder.Save(file);
    }

    /// <summary>In the middle of a plain 16:10 background, for the cards on the website.</summary>
    private static void SaveWide(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var height = element.ActualHeight + 80;
        var width = Math.Max(height * 1.6, element.ActualWidth + 80);
        height = width / 1.6;
        var drawing = new DrawingVisual();
        using (var d = drawing.RenderOpen())
        {
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF8)), null, new Rect(0, 0, width, height));
            var place = new Rect((width - element.ActualWidth) / 2, (height - element.ActualHeight) / 2, element.ActualWidth, element.ActualHeight);
            d.DrawRectangle(Brushes.White, null, place);
            d.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None }, null, place);
        }
        var image = new RenderTargetBitmap((int)(width * 2), (int)(height * 2), 192, 192, PixelFormats.Pbgra32);
        image.Render(drawing);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var file = File.Create(Path.Combine(_out, name + ".png"));
        encoder.Save(file);
    }

    private static void SaveScreen(string name)
    {
        var bounds = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        using var image = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
        using (var g = System.Drawing.Graphics.FromImage(image)) g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
        image.Save(Path.Combine(_out, name + ".png"));
    }

    private static async Task ScreensAsync()
    {
        var window = new MainWindow(true) { Width = 1240, Height = 760 };
        window.Show();
        await WaitFor(() => window.IsUnlocked && window.Vault.Servers.Count > 0, "The demo vault didn't open");
        window.ExpandAll();
        await window.DemoConnectAsync("CON-APP01");
        await window.DemoConnectAsync("FAB-APP01");
        await window.DemoConnectAsync("NW-WEB01");
        await Task.Delay(400);
        Save((FrameworkElement)window.Content, "main");
        window.OnShowAccounts(null, null);
        await Task.Delay(200);
        Save((FrameworkElement)window.Content, "accounts");

        var server = window.Vault.Servers.First(s => s.Name == "CON-DC01");
        var menu = window.MenuFor(new Node { Name = "CON-DC01", Icon = "", Color = Brushes.Black, CustomerId = server.CustomerId, Server = server });
        var connectAs = menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(i => i.Header as string == "Connect as");
        Require(connectAs.Items.OfType<System.Windows.Controls.MenuItem>().Count() == 4, "Connect as must offer Contoso's three RDP accounts and a typed one");

        Require(menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(i => i.Header as string == "Move to").Items.Count == 1, "A server must be offered the other places in its customer");
        var europe = window.MenuFor(new Node { Name = "West Europe", Icon = "", Color = Brushes.Black, CustomerId = server.CustomerId, FolderId = server.FolderId });
        var texts = europe.Items.OfType<System.Windows.Controls.MenuItem>().Select(i => (i.Header as System.Windows.Controls.TextBlock)?.Text ?? i.Header as string).ToList();
        Require(new[] { "Default account…", "Rename…", "Move to" }.All(texts.Contains), "A folder must offer default account, rename and move: " + string.Join(", ", texts));

        var customer = window.MenuFor(new Node { Name = "Contoso", Icon = "", Color = Brushes.Black, CustomerId = server.CustomerId });
        var hello = customer.Items.OfType<System.Windows.Controls.MenuItem>().Single(i => i.Header as string == "Windows Hello").Items.OfType<System.Windows.Controls.MenuItem>().ToList();
        Require(hello.Count == 5 && hello.Single(i => i.IsChecked).Header is System.Windows.Controls.TextBlock { Text: "Default (Once until RCM locks)" }, "A customer must follow the default until something else is chosen");

        var secured = new Window { Content = MainWindow.SecuredPanel(await MemoryStore.CreateDemoAsync()), SizeToContent = SizeToContent.WidthAndHeight, FontSize = 13 };
        secured.Show();
        await Task.Delay(300);
        Save((FrameworkElement)secured.Content, "secured");
        secured.Content = MainWindow.SecuredPanel(await MemoryStore.CreateDemoAsync(), false);
        await Task.Delay(300);
        SaveWide((FrameworkElement)secured.Content, "product-security");
        secured.Close();
        Save((FrameworkElement)window.Content, "connected");

        window.LockForTest();
        await Task.Delay(500);
        Require(!window.ShowsWork && !window.IsUnlocked && window.TreeIsEmpty && window.Vault.Accounts.Count == 0, "Locking must hide the sessions and drop the vault");
        Require(window.ConnectedTabs == 3, "Locking must keep the sessions connected");
        try { await window.DemoConnectAsync("DC1", server, new Account { Id = "e", CustomerId = server.CustomerId, Name = "e", UserName = "e@example.com", Type = AccountType.EntraId }); Require(false, "A locked RCM must not connect"); }
        catch (RuleException) { }
        Save((FrameworkElement)window.Content, "locked");
        window.Hide();
    }

    private static async Task PicturesAsync()
    {
        var window = new MainWindow(true) { Width = 1600, Height = 1000 };
        window.Show();
        try
        {
            await WaitFor(() => window.IsUnlocked && window.Vault.Servers.Count > 0, "The demo vault didn't open");
            await window.PrepareForPicturesAsync();
            async Task Picture(string name) { await Task.Delay(400); Save((FrameworkElement)window.Content, "product-" + name, true); }
            await Picture("servers");
            window.SearchFor("web");
            await Picture("search");
            window.SearchFor("");
            window.OnShowAccounts(null, null);
            await Picture("accounts");
        }
        finally { window.Hide(); }
    }

    private static string? _hostKey;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    /// <summary>RCM with an SSH and an RDP session to this build machine. The names are invented, the sessions are real.</summary>
    private static async Task RealPicturesAsync(string user, string password)
    {
        // Sign out the earlier session of the throwaway account, so the new one starts with the choices made below.
        using (var signOut = Process.Start(new ProcessStartInfo("cmd.exe", $"/c for /f \"tokens=2\" %i in ('query session {user}') do logoff %i") { CreateNoWindow = true })!) await signOut.WaitForExitAsync();
        var profile = Path.Combine(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!, user);
        var open = Path.Combine(profile, "open.ps1");
        File.WriteAllText(open, "$shell = New-Object -ComObject Shell.Application\n$shell.Open('C:\\Windows')\nStart-Sleep 3\nforeach ($w in $shell.Windows()) { $w.Left = 330; $w.Top = 60; $w.Width = 975; $w.Height = 700 }\n");
        var startup = Directory.CreateDirectory(Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup")).FullName;
        File.WriteAllText(Path.Combine(startup, "open.cmd"), $"@start \"\" /min powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{open}\"\r\n");

        var window = new MainWindow(true) { Width = 1600, Height = 1000, Left = 0, Top = 0, Topmost = true };
        window.Show();
        MainWindow.RealSessionsInDemo = true;
        try
        {
            await WaitFor(() => window.IsUnlocked && window.Vault.Servers.Count > 0, "The demo vault didn't open");
            await window.PrepareForPicturesAsync();
            await window.ConnectForPictureAsync("CON-WEB01", "con-ssh", new Server { CustomerId = "", Name = "", Address = "127.0.0.1", HostKey = _hostKey }, new Account { CustomerId = "", Name = "", UserName = user }, new Secret(password));
            var ssh = (SshSession)window.ActiveSession!;
            Require(ssh.IsConnected, "No SSH sign-in. " + ssh.Message);
            await Task.Delay(1500);
            // The usual prompt holds the name of the build machine.
            foreach (var command in new[] { "prompt $P$G", "cls", "ver", "dir C:\\Windows\\Web" }) { ssh.Send(command + "\r"); await Task.Delay(700); }
            SaveContent(window, "product-session-ssh");
            // Explorer's own setting "Show desktop icons".
            ssh.Send("reg add HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced /v HideIcons /t REG_DWORD /d 1 /f\r");
            await Task.Delay(1500);

            await window.ConnectForPictureAsync("CON-APP01", "con-admin", new Server { CustomerId = "", Name = "", Address = "rcm-self.test" }, new Account { CustomerId = "", Name = "", UserName = user, Domain = Environment.MachineName }, new Secret(password));
            await WaitFor(() => window.ActiveSession!.IsConnected, "No RDP sign-in", 75);
            await Task.Delay(25000);
            // A message about the build machine's paging file, in the throwaway account's own session.
            ssh.Send("taskkill /F /IM SystemPropertiesPerformance.exe\r");
            await Task.Delay(3000);
            // Away from the remote screen, so no tooltip is in the picture.
            SetCursorPos(900, 20);
            await Task.Delay(2500);
            SaveContent(window, "product-session-rdp");
        }
        finally { MainWindow.RealSessionsInDemo = false; window.CloseTabsForTest(); window.Hide(); }
    }

    /// <summary>From the screen, because remote screens are native windows. Only what is inside the window.</summary>
    private static void SaveContent(Window window, string name)
    {
        var content = (FrameworkElement)window.Content;
        var from = content.PointToScreen(new Point(0, 0));
        var to = content.PointToScreen(new Point(content.ActualWidth, content.ActualHeight));
        using var image = new System.Drawing.Bitmap((int)(to.X - from.X), (int)(to.Y - from.Y));
        using (var g = System.Drawing.Graphics.FromImage(image)) g.CopyFromScreen((int)from.X, (int)from.Y, 0, 0, image.Size);
        image.Save(Path.Combine(_out, name + ".png"));
    }

    private static async Task FavoritesAsync()
    {
        var window = new MainWindow(true) { Width = 1240, Height = 760 };
        window.Show();
        await WaitFor(() => window.IsUnlocked, "The demo vault didn't open");
        Node First() => ((IEnumerable<Node>)window.Tree.ItemsSource).First();
        Require(!First().IsFavorites, "Without favorites there must be no group");
        var server = window.Vault.Servers[0];
        window.ToggleFavorite(server);
        window.ToggleFavorite(window.Vault.Servers[^1]);
        Require(First() is { IsFavorites: true, IsExpanded: true, Children.Count: 2 }, "The favorites must be at the top");
        Require(First().Children.Single(n => n.Server!.Id == server.Id).CustomerId == server.CustomerId, "A favorite must keep its environment, or it could get the wrong account");
        Require(window.MenuFor(First()).Items.Count == 1, "The group itself has nothing to change");
        await window.SyncAsync(true);
        Require(First().Children.Count == 2, "The favorites must still be there after a sync");
        Require(window.SyncMenu().Items.Count == 4, "Both kinds of sync and Work offline must be there");
        Require(string.Join(" ", window.KeeperMenu("keepersecurity.eu").Items.Cast<MenuItem>().Select(i => i.ToolTip)) == "https://keepersecurity.eu/vault/ https://keepersecurity.eu/console/", "Keeper must open in the user's own region");
        Require(window.KeeperMenu("").Items.Cast<MenuItem>().All(i => !i.IsEnabled), "Without a region nothing may open");
        await Task.Delay(300);
        Save((FrameworkElement)window.Content, "favorites");
        window.ToggleFavorite(server);
        window.ToggleFavorite(window.Vault.Servers[^1]);
        Require(!First().IsFavorites, "The group must disappear with the last favorite");
        window.Hide();
    }

    private static async Task ViewAsync()
    {
        var window = new MainWindow(true) { Width = 1240, Height = 760 };
        window.Show();
        await WaitFor(() => window.IsUnlocked, "The demo vault didn't open");
        await Task.Delay(200);
        var width = window.Sessions.ActualWidth;
        window.PeekList();
        Require(!window.ListIsOpen, "A list that is always there must not open once more");
        window.ToggleList();
        await Task.Delay(200);
        Require(window.ListIsHidden && window.Sessions.ActualWidth > width + 200, "Hiding the list must give more room");
        window.PeekList();
        await Task.Delay(100);
        Require(window.ListIsOpen && window.Tree.IsVisible && window.Tree.Items.Count > 0, "The list must open at the left edge");
        Save(window.ListFrame, "list-open");
        await WaitFor(() => !window.ListIsOpen, "The list must hide itself again", 5);
        await window.ConnectForPictureAsync(window.Vault.Servers[0].Name, window.Vault.Accounts[0].Name, window.Vault.Servers[0], window.Vault.Accounts[0], new Secret("x"));
        await Task.Delay(200);
        Save((FrameworkElement)window.Content, "list-hidden");
        window.SetFullScreen(true);
        await Task.Delay(300);
        Require(window.WindowStyle == WindowStyle.None && !window.TopBar.IsVisible && window.SessionBar.IsVisible, "Full screen must leave the way back");
        window.PeekList();
        window.LockForTest();
        await WaitFor(() => !window.IsUnlocked, "RCM must lock");
        Require(!window.ListIsOpen, "The list must never be shown over the lock page");
        window.SetFullScreen(false);
        var server = window.ActiveSession!.Server;
        var menu = window.ScreenSizeMenu(server);
        ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(((MenuItem)window.ScreenSizeMenu(server).Items[1]).IsChecked && !((MenuItem)window.ScreenSizeMenu(server).Items[0]).IsChecked, "The chosen size must be remembered");
        window.CloseTabsForTest();
        window.Hide();
    }

    private static async Task OfflineAsync()
    {
        await Show(MainWindow.OfflineForm(null, false, default, out _), "offline-on");
        await Show(MainWindow.OfflineForm(null, true, new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc), out _), "offline-off");
        // With Windows' own protection of the file.
        var data = System.Text.Encoding.UTF8.GetBytes("Contoso");
        Require(WindowsProtection.Unprotect(WindowsProtection.Protect(data)).AsSpan().SequenceEqual(data), "The file must open again for the same user");

        var window = new MainWindow(true) { Width = 1240, Height = 760 };
        window.Show();
        await WaitFor(() => window.IsUnlocked, "The demo vault didn't open");
        var store = await MemoryStore.CreateDemoAsync();
        await window.OfflineCopy.TurnOnAsync(store, "demo");
        await window.UseForTestAsync(store);
        Require(window.OfflineCopy.CanOpen(DateTime.UtcNow), "A sync must make the copy");
        Require(window.SyncMenu().Items.OfType<MenuItem>().Any(i => i.IsChecked), "The menu must show that it is on");
        var made = window.OfflineCopy.SavedAt;
        var servers = window.Vault.Servers.Count;
        await window.UseForTestAsync(window.OfflineCopy.Open("demo", DateTime.UtcNow));
        Require(window.Vault.Servers.Count == servers && window.OfflineCopy.SavedAt == made, "The servers must be there, and working offline must not make the copy younger");
        Require(((string)window.SecuredButton.Content).Contains("Offline") && window.SyncMenu().Items.Count == 2, "RCM must say that it is offline");
        await window.DemoConnectAsync(window.Vault.Servers[0].Name);
        Require(window.ConnectedTabs == 1, "It must be possible to connect");
        await Task.Delay(300);
        Save((FrameworkElement)window.Content, "offline");
        window.Hide();

        var folder = Directory.CreateTempSubdirectory("rcm-offline").FullName;
        var panel = new UnlockPanel();
        var host = new Window { Width = 1000, Height = 800, Content = panel };
        host.Show();
        try
        {
            var path = Path.Combine(folder, "keeper.dat");
            KeeperSignIn.RememberEmail(new KeeperSecurity.Configuration.JsonConfigurationStorage(new DpapiConfigurationLoader(path)), "someone@contoso.com");
            var asking = new SignInWizard(panel, path).AskAsync("", "Work offline");
            var content = (System.Windows.Controls.StackPanel)((System.Windows.Controls.Border)((System.Windows.Controls.StackPanel)panel.Child).Children[0]).Child;
            Save(panel, "offline-unlock");
            content.Children.OfType<System.Windows.Controls.Button>().Single(b => (string)b.Content == "Work offline").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require((await asking).Email == "", "The button must open the copy, not Keeper");
        }
        finally { host.Close(); Directory.Delete(folder, true); }
    }

    private static async Task DialogsAsync()
    {
        var store = await MemoryStore.CreateDemoAsync();
        var vault = await store.LoadAsync();
        await Show(Dialogs.ServerForm(null, vault.Servers[0], vault, out var server), "server");
        Require(server().Name == vault.Servers[0].Name, "The server form must return what it shows");
        await Show(Dialogs.AccountForm(null, vault.Accounts[0], out var account), "account");
        await Show(Dialogs.AccountForm(null, new Account { CustomerId = vault.Customers[0].Id, Name = "", UserName = "", IsOwn = true }, out var own), "account-own");
        Require(own().Item1 is { IsOwn: true, IsMyDefault: false } && !account().Item1.IsOwn, "A new account must be personal, and an old one must stay where it is");
        await Show(Dialogs.OwnLoginForm(null, "someone@contoso.com", vault, vault.Customers[0].Id, out var login), "my-login");
        Require(login().Logins is [{ UserName: "someone@contoso.com", IsOwn: true, IsMyDefault: true }] only && only[0].CustomerId == vault.Customers[0].Id, "A login may only be used in the environments that are chosen");
        var remember = Dialogs.SignInForm(null, vault.Servers[0], new Account { CustomerId = vault.Servers[0].CustomerId, Name = "", UserName = "someone@contoso.com", IsOwn = true, IsMyDefault = true }, out var remembered);
        await Show(remember, "sign-in-remember");
        Require(remembered().Item1 is { Id: "", IsOwn: true, IsMyDefault: true }, "A login that is kept must become the user's own");
        var typed = Dialogs.SignInForm(null, vault.Servers[0], new Account { CustomerId = vault.Servers[0].CustomerId, Name = "", UserName = "someone@contoso.com" }, out var signIn);
        await Show(typed, "sign-in");
        Require(signIn() is ({ Id: "", UserName: "someone@contoso.com" }, null), "The sign-in form must return what it shows");
        Require(!signIn().Item1.IsOwn, "A login may only be kept when the user has chosen it");
        Require(account().Item2 is null, "An untouched password must stay unchanged");
        await Show(Dialogs.MasterPasswordForm(null, "Use con-admin-t0 on CON-DC01", store.IsMasterPassword), "master-password");
        await Show(Dialogs.FolderDefaultForm(null, vault.Folders[0], vault, out var folderDefault), "folder-default");
        Require(folderDefault() == (null, false), "Nothing may change unless it is chosen");
        await Show(Dialogs.EnvironmentForm(null, null, vault, null, "", out var environment), "environment");
        Require(environment() is { Tier0: false, TeamId: null, Tier0TeamId: null }, "A new environment must be shared with nobody by default");
        RocketServer Rocket(string customer, string name, params string[] path) => new(customer, path, name, name.ToLowerInvariant() + ".example", 0, Protocol.Rdp);
        var there = vault.Customers[0];
        var export = new RocketFile([new(there.Name, [.. vault.Servers.Where(s => s.CustomerId == there.Id).Select(s => new RocketServer(there.Name, [], s.Name, s.Address, s.Port, s.Protocol))], []), new("Hosting", [Rocket("Hosting", "TT-APP01", "Tailspin"), Rocket("Hosting", "WW-APP01", "Wide World")], [])], ["OLD: Telnet isn't supported"]);
        await Show(Dialogs.ImportForm(null, export, vault, out var import), "import");
        Require(import().Chosen is [{ Name: "Hosting" }], "Only environments that aren't in RCM may be preselected, also without accounts");
        var csv = CsvImport.Read("Name;Address;Folder\nTW-APP01;tw-app01.example;Berlin\nTW-APP02;tw-app02.example;Rome", "Tailspin");
        await Show(Dialogs.ImportForm(null, csv, vault, out var fromCsv, true), "import-csv");
        Require(fromCsv().Chosen is [{ Name: "Tailspin", Servers.Count: 2 }], "New servers from a CSV file must be selected");
    }

    private sealed class RecordingEndpoint : IKeeperEndpoint
    {
        public readonly List<string> Sent = [];
        public Task<byte[]> ExecuteRest(string endpoint, Authentication.ApiRequestPayload payload)
        {
            if (endpoint == "authentication/start_login") { var r = Authentication.StartLoginRequest.Parser.ParseFrom(payload.Payload); Sent.Add($"{r.Username} {r.LoginType}"); }
            return Task.FromResult(Array.Empty<byte>());
        }
        public string ClientVersion { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Locale { get; set; } = "";
        public string Server { get; set; } = "";
        public int ServerKeyId => 1;
        public System.Net.IWebProxy? WebProxy { get; set; }
        public bool IgnoreCertificateErrors => false;
        public string PushServer() => "";
        public byte[] EncryptWithKeeperKey(byte[] data, int keyId) => data;
    }

    private static async Task PasskeyAsync()
    {
        var recorded = new RecordingEndpoint();
        var endpoint = new PasskeyEndpoint(recorded);
        Task Send(string name) => endpoint.ExecuteRest("authentication/" + name, new Authentication.ApiRequestPayload
            { Payload = Google.Protobuf.MessageExtensions.ToByteString(new Authentication.StartLoginRequest { Username = "a" }) });
        await Send("start_login");
        await Send("passkey/verify_authentication");
        await Send("start_login");
        await Send("start_login");
        Require(string.Join(", ", recorded.Sent) == "a Normal, a PasskeyBio, a Normal", "Sent: " + string.Join(", ", recorded.Sent));
    }

    private static Task RememberEmailAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var path = Path.Combine(folder, "keeper.dat");
            Require(KeeperSignIn.LastEmail(path) == "", "A new PC has no email");
            var storage = new JsonConfigurationStorage(new DpapiConfigurationLoader(path));
            var settings = storage.Get();
            settings.LastServer = "keepersecurity.eu";
            storage.Put(settings);
            KeeperSignIn.RememberEmail(storage, "someone@contoso.com");
            Require(KeeperSignIn.LastEmail(path) == "someone@contoso.com", "The email is filled in next time");
            Require(storage.Get().LastServer == "keepersecurity.eu", "The other settings are kept");
            Require(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("contoso"), "The email is encrypted on disk");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        return Task.CompletedTask;
    }

    private static async Task HelpAsync()
    {
        var window = new MainWindow(true) { Width = 1240, Height = 760 };
        window.Show();
        await WaitFor(() => window.IsUnlocked, "The demo vault didn't open");
        await Task.Delay(300);
        Save((FrameworkElement)window.Content, "empty");
        var help = await window.OpenHelpAsync();
        async Task<string> Ask(string script) => System.Text.Json.JsonSerializer.Deserialize<string>(await help.AskPageAsync(script)) ?? "";
        var problems = await Ask("window.helpProblems.join('; ')");
        Require(problems == "", "What's new must follow Invardia's rules: " + problems);
        foreach (var (page, text) in new[] { ("whats-new", HelpWindow.NewestVersion!), ("docs", "What RCM is"), ("words", "Host key"), ("support", Contact.Support) })
        {
            await help.OpenAsync(page);
            Require((await Ask("document.getElementById('page').innerText")).Contains(text), $"The page {page} must show {text}");
            await Task.Delay(200);
            await help.SavePictureAsync(Path.Combine(_out, "help-" + page + ".png"));
        }
        Require(await Ask("(openHelp('whats-new'), String(document.querySelectorAll('.wn-card').length))") == Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "help", "whats-new")).Length.ToString(), "Every version must have its card");
        Require(await Ask("(openHelp('docs'), [...Array(document.querySelectorAll('aside button').length).keys()].map(i => { document.querySelectorAll('aside button')[i].click(); return document.querySelector('article').innerText; }).filter(t => /\\*\\*|\\]\\(|^#|^\\|/m.test(t)).join('\\n---\\n'))") == "", "Every page of the documentation must be shown as text, not as code");
        // A version without its own news must not be released.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            Require("Version " + HelpWindow.NewestVersion == MainWindow.VersionText, $"What's new is about {HelpWindow.NewestVersion}, but this is {MainWindow.VersionText}");
        help.Close();
        window.Hide();
    }

    private static async Task NewPcAsync()
    {
        // The whole sign-in from a new PC, against an imitation of Keeper. It must reach the master password every time.
        await ApproveAsync("code", ("Send me an email", ""), ("Continue", "111 111"));
        await ApproveAsync("wrong code first", ("Send me an email", ""), ("Continue", "999999"), ("Continue", "111111"));
        await ApproveAsync("new email", ("Send me an email", ""), ("Send a new email", ""), ("Continue", "111111"));
        await ApproveAsync("link in the email", ("Send me an email", ""), ("Continue", ""));
    }

    private static async Task ApproveAsync(string way, params (string Button, string Text)[] answers)
    {
        var folder = Directory.CreateTempSubdirectory("rcm-new-pc").FullName;
        try
        {
            var keeper = new NewPcKeeper(answers[^1] == ("Continue", ""));
            var user = new ScriptedUser(answers);
            try { await KeeperSignIn.SignInAsync("someone@contoso.com", KeeperSignIn.Regions[0], Path.Combine(folder, "keeper.dat"), user, () => IntPtr.Zero, keeper); }
            catch (RuleException) { /* The user stops at the master password. */ }
            Require(user.Asked.LastOrDefault() == "Master password", $"{way}: must go on to the master password. Asked: {string.Join(" | ", user.Asked)}");
            Require(user.Left == 0, $"{way}: {user.Left} answers weren't asked for");
            Require(keeper.Emails == answers.Count(a => a.Button.Contains("email")), $"{way}: {keeper.Emails} emails were sent");
            if (answers.Any(a => a.Text == "999999")) Require(user.Messages.Any(m => m.Contains("Wrong code from the email")), "A wrong code must be said");
        }
        finally { Directory.Delete(folder, true); }
    }

    private sealed class ScriptedUser((string Button, string Text)[] answers) : ISignInPrompts
    {
        private int _next;
        public readonly List<string> Asked = [], Messages = [];
        public int Left => answers.Length - _next;
        public Task<PromptAnswer> AskAsync(Prompt prompt, System.Threading.CancellationToken cancellation)
        {
            Asked.Add(prompt.Title);
            Messages.Add(prompt.Message);
            if (prompt.Title == "Master password" || Left == 0) return Task.FromResult<PromptAnswer>(null!);
            var (button, text) = answers[_next++];
            var index = Array.IndexOf(prompt.Buttons, button);
            Require(index >= 0, $"No button '{button}', only: {string.Join(" | ", prompt.Buttons)}");
            Require(prompt.AskText || text == "", $"Nothing to type the code in at: {prompt.Message}");
            return Task.FromResult(new PromptAnswer(index, text));
        }
        public void ShowProgress(string text) { }
        public void Log(string what, string detail) { }
    }

    /// <summary>Answers like Keeper does when it doesn't know the PC. The link in the email is pressed as soon as it is sent.</summary>
    private sealed class NewPcKeeper(bool pressLink) : IKeeperEndpoint
    {
        private bool _approved;
        private readonly bool _pressLink = pressLink;
        public int Emails { get; private set; }
        private static Google.Protobuf.ByteString Bytes(params byte[] b) => Google.Protobuf.ByteString.CopyFrom(b);
        private static byte[] Raw(Google.Protobuf.IMessage m) => Google.Protobuf.MessageExtensions.ToByteArray(m);
        public Task<byte[]> ExecuteRest(string endpoint, Authentication.ApiRequestPayload payload) => Task.FromResult(Answer(endpoint["authentication/".Length..], payload.Payload));
        private byte[] Answer(string name, Google.Protobuf.ByteString sent)
        {
            switch (name)
            {
                case "register_device": return Raw(new Authentication.Device { EncryptedDeviceToken = Bytes(1, 2, 3) });
                case "request_device_verification": Emails++; _approved = _pressLink; return [];
                case "validate_device_verification_code":
                    var code = Authentication.ValidateDeviceVerificationCodeRequest.Parser.ParseFrom(sent).VerificationCode;
                    if (Emails == 0 || code != "111111") throw new KeeperApiException("bad_code", "Wrong code from the email");
                    _approved = true;
                    return [];
                case "start_login":
                    var answer = new Authentication.LoginResponse { LoginState = _approved ? Authentication.LoginState.RequiresAuthHash : Authentication.LoginState.DeviceApprovalRequired, EncryptedLoginToken = Bytes(7) };
                    answer.Salt.Add(new Authentication.Salt { Name = "Master", Salt_ = Bytes(new byte[16]), Iterations = 1000 });
                    return Raw(answer);
                default: throw new InvalidOperationException("The imitation doesn't know " + name);
            }
        }
        public string ClientVersion { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Locale { get; set; } = "";
        public string Server { get; set; } = "keepersecurity.eu";
        public int ServerKeyId => 1;
        public System.Net.IWebProxy? WebProxy { get; set; }
        public bool IgnoreCertificateErrors => false;
        public string PushServer() => "127.0.0.1";
        public byte[] EncryptWithKeeperKey(byte[] data, int keyId) => data;
    }

    private static Task SecondFactorAsync()
    {
        const TwoFactorChannel App = TwoFactorChannel.Authenticator, Sms = TwoFactorChannel.TextMessage;
        string Show(TwoFactorQuestion q) => $"{q.Message} [{q.AskCode}] " + string.Join(" | ", q.Options.Select(o => $"{o.Action} {o.Channel}"));
        void Expect(string expected, TwoFactorQuestion q) => Require(Show(q) == expected, $"Expected '{expected}', got '{Show(q)}'");
        // The text message is listed first, but the code from the app must be sent as a code from the app.
        Expect("Enter the code from your authenticator app. [True] UseCode Authenticator | SendText TextMessage", TwoFactorQuestion.Create([Sms, App], false, null, false, "12"));
        Expect("Enter the code from the text message to 12. [True] UseCode TextMessage | SendText TextMessage | UseOtherMethod Authenticator", TwoFactorQuestion.Create([Sms, App], false, Sms, true, "12"));
        Expect("Keeper can send you a code in a text message. [False] SendText TextMessage", TwoFactorQuestion.Create([Sms], false, null, false, ""));
        Expect("Enter the code from your authenticator app. [True] UseCode Authenticator | SecurityKey SecurityKey", TwoFactorQuestion.Create([App], true, null, false, ""));
        Expect("Confirm that it's you. [False] SecurityKey SecurityKey", TwoFactorQuestion.Create([], true, null, false, ""));
        Require(TwoFactorQuestion.CodeCountsFor(true) == TwoFactorDuration.Every30Days, "With a passkey, the code counts for 30 days");
        Require(TwoFactorQuestion.CodeCountsFor(true, Authentication.TwoFactorExpiration.TwoFaExp12Hours) == TwoFactorDuration.Every12Hours && TwoFactorQuestion.CodeCountsFor(true, Authentication.TwoFactorExpiration.TwoFaExpNever) == TwoFactorDuration.Every30Days,
            "A shorter time in Keeper must be followed, and never more than 30 days");
        var asked = new Authentication.LoginResponse { LoginState = Authentication.LoginState.Requires2Fa };
        asked.Channels.Add(new Authentication.TwoFactorChannelInfo { MaxExpiration = Authentication.TwoFactorExpiration.TwoFaExpNever });
        asked.Channels.Add(new Authentication.TwoFactorChannelInfo { MaxExpiration = Authentication.TwoFactorExpiration.TwoFaExp24Hours });
        Require(PasskeyEndpoint.Longest(asked) == Authentication.TwoFactorExpiration.TwoFaExp24Hours && PasskeyEndpoint.Longest(new Authentication.LoginResponse()) is null, "The strictest time that Keeper allows must be read");
        Require(TwoFactorQuestion.CodeCountsFor(false) == TwoFactorDuration.EveryLogin, "Without a passkey, the code is asked for every time");
        try { TwoFactorQuestion.Create([], false, null, false, ""); Require(false, "No usable method must be refused"); } catch (RuleException) { }
        return Task.CompletedTask;
    }

    private static async Task UpdateAsync()
    {
        // An own little "GitHub" and a clone of it, so nothing real is touched.
        var root = Directory.CreateTempSubdirectory("rcm-update").FullName;
        var (hub, dev, pc) = (Path.Combine(root, "hub"), Path.Combine(root, "dev"), Path.Combine(root, "pc"));
        string Git(string folder, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true };
            foreach (var a in new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" }.Concat(arguments)) start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "git " + string.Join(' ', arguments));
            return output.Trim();
        }
        void Commit(string text)
        {
            File.WriteAllText(Path.Combine(dev, "install.ps1"), $"param([switch]$NoStart)\n# {text}\nWrite-Output 'Building'\nWrite-Output \"INSTALLED $PSScriptRoot\\install.ps1\"\n");
            Git(dev, "add", "."); Git(dev, "commit", "-q", "-m", text);
        }
        Git(root, "init", "-q", "--bare", "-b", "main", hub);
        Git(root, "clone", "-q", hub, dev);
        Commit("First");
        Git(dev, "push", "-q", "origin", "HEAD:main", "HEAD:release");
        Git(root, "clone", "-q", hub, pc);
        var updater = new Updater(pc, Git(pc, "rev-parse", "HEAD"), "release");
        Require((await updater.CheckAsync()).Count == 0, "The newest version must not offer an update");
        Commit("Second");
        Git(dev, "push", "-q", "origin", "HEAD:main");
        Require((await updater.CheckAsync()).Count == 0, "A version that hasn't passed the checks must not be offered");
        Git(dev, "push", "-q", "origin", "HEAD:release");
        var changes = await updater.CheckAsync();
        Require(changes.Count == 1 && changes[0] == "Second", "The change must be listed");
        Require(File.Exists(await updater.InstallAsync()) && Git(pc, "rev-parse", "HEAD") == Git(dev, "rev-parse", "HEAD"), "The new version must be installed");

        Commit("Third");
        Git(dev, "push", "-q", "origin", "HEAD:release");
        File.WriteAllText(Path.Combine(pc, "own.txt"), "x"); Git(pc, "add", "."); Git(pc, "commit", "-q", "-m", "Own");
        await updater.CheckAsync();
        try { await updater.InstallAsync(); Require(false, "Own changes must stop the update"); } catch (RuleException) { }
        await Show(MainWindow.UpdateForm(null, changes), "update");
    }

    private static async Task WizardAsync()
    {
        var folder = Directory.CreateTempSubdirectory("rcm-wizard").FullName;
        var panel = new UnlockPanel();
        var window = new Window { Width = 1000, Height = 800, Content = panel };
        window.Show();
        try
        {
            var path = Path.Combine(folder, "keeper.dat");
            var content = (System.Windows.Controls.StackPanel)((System.Windows.Controls.Border)((System.Windows.Controls.StackPanel)panel.Child).Children[0]).Child;
            void Click(string start) => content.Children.OfType<System.Windows.Controls.Button>().Single(b => ((string)b.Content).StartsWith(start)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            bool Has(string start) => content.Children.OfType<System.Windows.Controls.Button>().Any(b => ((string)b.Content).StartsWith(start));

            var wizard = new SignInWizard(panel, path);
            var asking = wizard.AskAsync("");
            Save(panel, "setup-1");
            Save(panel, "product-setup", true);
            Click("United States");
            await WaitFor(() => Has("Back"), "The email wasn't asked for", 5);
            Click("Back");
            await WaitFor(() => Has("Europe"), "Back must show the regions", 5);
            Click("Europe");
            await WaitFor(() => Has("Continue"), "The email wasn't asked for", 5);
            Save(panel, "setup-2");
            content.Children.OfType<System.Windows.Controls.TextBox>().Single().Text = "someone@contoso.com";
            Click("Continue");
            var (email, region) = await asking;
            Require(email == "someone@contoso.com" && region.Server == "keepersecurity.eu" && panel.Step == "Step 3 of 3" && wizard.IsNewPc, "The answers must reach the sign-in");

            // A PC that has signed in before keeps its region and is asked only for the email.
            var storage = new KeeperSecurity.Configuration.JsonConfigurationStorage(new DpapiConfigurationLoader(path));
            var settings = storage.Get();
            settings.LastServer = "keepersecurity.com";
            storage.Put(settings);
            KeeperSignIn.RememberEmail(storage, "someone@contoso.com");
            var known = new SignInWizard(panel, path);
            asking = known.AskAsync("");
            Require(!known.IsNewPc && panel.Step == "" && Has("Continue") && !Has("Change") && !Has("Back"), "A known PC must not see the setup");
            Click("Continue");
            Require((await asking).Region.Server == "keepersecurity.com", "The region must be kept");
            settings.LastServer = "keepersecurity.evil.example";
            storage.Put(settings);
            Require(KeeperSignIn.LastRegion(path).Server == "keepersecurity.eu", "Only Keeper's own servers may be used");
            await Show(MainWindow.ReadyForm(null), "setup-ready");
        }
        finally { window.Close(); Directory.Delete(folder, true); }
    }

    private sealed class Website(string version, byte[] setup, System.Security.Cryptography.RSA signer) : System.Net.Http.HttpMessageHandler
    {
        public string Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(setup));
        public long Sequence = 5;
        private string Signed()
        {
            var manifest = System.Text.Encoding.UTF8.GetBytes($$"""{"product":"RemoteConnectManager","kind":"code","version":"{{version}}","sha256":"{{Hash}}","size":{{setup.Length}},"sequence":{{Sequence}},"changes":[{"version":"{{version}}","text":"New"}]}""");
            return System.Text.Json.JsonSerializer.Serialize(new { manifestB64 = Convert.ToBase64String(manifest), signature = Convert.ToBase64String(signer.SignData(manifest, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)) });
        }
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellation) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("latest.json")
                    ? new System.Net.Http.StringContent(Signed())
                    : new System.Net.Http.ByteArrayContent(setup)
            });
    }

    private static async Task WebUpdateAsync()
    {
        var folder = Directory.CreateTempSubdirectory("rcm-web").FullName;
        try
        {
            var signed = Environment.ProcessPath is { } p && Path.GetFileName(p).StartsWith("dotnet", StringComparison.OrdinalIgnoreCase) ? p : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
            var unsigned = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
            var publisher = FileSignature.SignedBy(signed);
            Require(!string.IsNullOrEmpty(publisher), "A signed file must show its publisher, or this check proves nothing");
            Require(FileSignature.SignedBy(unsigned) is null, "An unsigned file has no publisher");
            var changed = File.ReadAllBytes(signed);
            changed[changed.Length / 2] ^= 1;
            File.WriteAllBytes(Path.Combine(folder, "changed.exe"), changed);
            Require(FileSignature.SignedBy(Path.Combine(folder, "changed.exe")) is null, "A changed file must not count as signed");

            using var key = System.Security.Cryptography.RSA.Create(2048);
            using var other = System.Security.Cryptography.RSA.Create(2048);
            Require(FileSignature.IsUnsigned(unsigned) && !FileSignature.IsUnsigned(signed) && !FileSignature.IsUnsigned(Path.Combine(folder, "changed.exe")), "Only a file without any signature is unsigned");
            WebUpdater Updater(Website site) => new(new Uri("https://example.com/rcm/latest.json"), new Version(1, 0, 1), new System.Net.Http.HttpClient(site), Path.Combine(folder, "Update"), key);
            try { await Updater(new Website("9.0.1", File.ReadAllBytes(unsigned), other)).CheckAsync(); Require(false, "A list with another signature must be refused"); }
            catch (RuleException e) { Require(e.Message.Contains("isn't signed by Invardia"), e.Message); }

            await Updater(new Website("9.0.1", File.ReadAllBytes(unsigned), key)).CheckAsync();
            try { await Updater(new Website("9.0.1", File.ReadAllBytes(unsigned), key) { Sequence = 4 }).CheckAsync(); Require(false, "An old list must be refused"); }
            catch (RuleException e) { Require(e.Message.Contains("older than one"), e.Message); }

            async Task Refused(byte[] setup, string reason, string? hash = null)
            {
                var site = new Website("9.0.1", setup, key);
                if (hash is not null) site.Hash = hash;
                var updater = Updater(site);
                Require((await updater.CheckAsync()).SequenceEqual(["New"]), "The change must be listed");
                try { await updater.InstallAsync(); Require(false, "It must be refused: " + reason); }
                catch (RuleException e) { Require(e.Message.Contains(reason), $"Refused for another reason: {e.Message}"); }
                Require(Directory.GetFiles(Path.Combine(folder, "Update")).Length == 0, "A refused file must be removed");
            }
            // It gets as far as the version, so a file without a Windows signature is accepted when the list is signed.
            await Refused(File.ReadAllBytes(unsigned), "another version");
            await Refused(changed, "isn't signed by");
            await Refused(File.ReadAllBytes(signed), "isn't signed by");
            await Refused(File.ReadAllBytes(signed), "downloaded correctly", new string('0', 64));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static async Task Show(FormDialog form, string name)
    {
        form.Show();
        await Task.Delay(300);
        Save(form, name); if (name is "sign-in" or "account") SaveWide(form, "product-" + name);
        form.Close();
    }

    private static Window Host(Session session)
    {
        var window = new Window { Width = 1000, Height = 700, Left = 0, Top = 0, Content = session };
        window.Show();
        return window;
    }

    private static readonly Account Someone = new() { Id = "a", CustomerId = "c", Name = "smoke", UserName = "smoke" };

    private static async Task RdpSettingsAsync()
    {
        var server = new Server { CustomerId = "c", Name = "x", Address = "x.example" };
        var session = new RdpSession(server, Someone);
        var window = Host(session);
        await Task.Delay(300);
        session.Control.CreateControl();
        session.Control.Configure(server, new SignIn("user@example.com", "", true, false), 1000, 700, 100);
        session.Control.Configure(server, new SignIn("user", "D", false, true), 1000, 700, 150);
        Require(Convert.ToInt32(session.Control.GetExtended("DesktopScaleFactor")) == 150 && Convert.ToInt32(session.Control.GetExtended("DeviceScaleFactor")) == 100, "Both scales must be set, or Windows ignores the first");
        dynamic ocx = session.Control.GetOcx()!;
        Require(ocx.AdvancedSettings9.RedirectClipboard == false && ocx.AdvancedSettings9.RedirectDrives == false, "Clipboard and drives must be off");
        Require(session.Control.PasswordPrompts == (false, false), "Windows must not ask for or remember passwords");
        Console.WriteLine($"      Windows RDP control version {ocx.Version}; accepts the Entra sign-in and Restricted Admin settings");
        session.Close();
        window.Close();
    }

    private static async Task RdpSessionAsync(string user, string password)
    {
        var server = new Server { CustomerId = "c", Name = "self", Address = "rcm-self.test" };
        var session = new RdpSession(server, Someone);
        var window = Host(session);
        var stages = new List<string>();
        session.Changed += () => { if (session.Stage != "Connecting" && !stages.Contains(session.Stage)) stages.Add(session.Stage); };
        await session.StartAsync(new SignIn(user, Environment.MachineName, false, false), new Secret(password));
        // Like maximizing the window while the server is still signing in.
        var first = session.Size;
        (window.Width, window.Height) = (window.Width - 60, window.Height - 40);
        try { await WaitFor(() => session.IsConnected, "No RDP sign-in", 75); }
        catch (TimeoutException) { SaveScreen("rdp-timeout"); throw new TimeoutException("No RDP sign-in. " + session.Message); }
        // Size is what the server reports, not what RCM asked for.
        string Window() { var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(session); return $"{(int)(session.ActualWidth * dpi.DpiScaleX) & ~1} × {(int)(session.ActualHeight * dpi.DpiScaleY)}"; }
        await WaitFor(() => session.Size == Window(), $"A size changed during the sign-in wasn't followed: {first}");
        Console.WriteLine($"      {first} became {session.Size}, changed during the sign-in");
        await Task.Delay(3000);
        SaveScreen("rdp");
        var before = session.Size;
        (window.Width, window.Height) = (820, 560);
        await WaitFor(() => session.Size != before && session.Size == Window(), "The size didn't follow the window");
        await Task.Delay(2500);
        SaveScreen("rdp-resized");
        Require(session.IsConnected, "The resize ended the session");
        Console.WriteLine($"      {before} became {session.Size} without losing the session");
        _at = "fixed size";
        session.SetScreenSize(new ScreenSize(1280, 720));
        await WaitFor(() => session.Size == "1280 × 720", "The fixed size wasn't used: " + session.Size);
        await Task.Delay(2000);
        _at = "picture of the fixed size";
        SaveScreen("rdp-fixed");
        _at = "size of the window again";
        session.SetScreenSize(null);
        await WaitFor(() => session.Size == Window(), "The size didn't follow the window again: " + session.Size);
        _at = "closing the session";
        Require(session.IsConnected, "A new size ended the session");
        Require(stages.SequenceEqual(["Contacting the server", "Signing in"]), "Shown while connecting: " + string.Join(", ", stages));
        session.Close();
        window.Close();
        Require(await RdpSession.WaitForClosedAsync(TimeSpan.FromSeconds(60)), "The closed session wasn't finished");
    }

    private static readonly Stopwatch _ended = new();

    /// <summary>Two real sessions in RCM's own window, closed in every way there is.</summary>
    /// <summary>
    /// Windows Server lets two people be signed in, and this build machine's own desktop is one of them. So the first session is signed in, and the
    /// second is connected and shows its screen, but Windows holds it at "There are too many users signed in" and ends it after about 30 seconds.
    /// </summary>
    private static async Task SeveralSessionsAsync(string user, string password, bool closeRcm)
    {
        var window = new MainWindow(true) { Width = 1240, Height = 760, Left = 0, Top = 0 };
        window.Show();
        MainWindow.RealSessionsInDemo = true;
        static bool HasScreen(Session? session) => session is RdpSession { Control.IsConnected: true };
        async Task Connect(string server, string account, string who, bool signedIn)
        {
            _at = "connecting as " + who;
            await window.ConnectForPictureAsync(server, account, new Server { CustomerId = "", Name = "", Address = "rcm-self.test" }, new Account { CustomerId = "", Name = "", UserName = who, Domain = Environment.MachineName }, new Secret(password));
            await WaitFor(() => signedIn ? window.ActiveSession!.IsConnected : HasScreen(window.ActiveSession), $"No RDP connection as {who}", 75);
        }
        async Task Again(bool signedIn)
        {
            _at = "connecting again";
            var before = window.ActiveSession;
            window.ReconnectForTest();
            await WaitFor(() => window.ActiveSession != before && (signedIn ? window.ActiveSession!.IsConnected : HasScreen(window.ActiveSession)), "It didn't connect again", 75);
        }
        try
        {
            await WaitFor(() => window.IsUnlocked && window.Vault.Servers.Count > 0, "The demo vault didn't open");
            await Connect("CON-APP01", "con-admin", user, true);
            if (!closeRcm) await Again(true);
            var first = window.ActiveSession!;
            await Connect("CON-SQL01", "con-admin", "con-two", false);
            // Time for the graphics channel, which is where Windows' fault is.
            await Task.Delay(3000);
            Require(first.IsConnected && HasScreen(window.ActiveSession), "Both must be connected");
            if (closeRcm) { _at = "closing RCM"; _ended.Start(); window.Close(); return; }

            await Again(false);
            await Task.Delay(3000);

            _at = "locking RCM";
            var again = window.ActiveSession!;
            window.LockForTest();
            await Task.Delay(1500);
            Require(!window.IsUnlocked && first.IsConnected && HasScreen(again), "Locking must leave the sessions connected");

            // RCM is still locked here. No patience at all, so this is what the user sees when a server doesn't answer.
            _at = "closing a tab";
            RdpSession.Patience = TimeSpan.Zero;
            window.CloseActiveForTest();
            Require(window.StatusForTest.Contains("may still be open on CON-SQL01"), "It must say that the session may be open: " + window.StatusForTest);
            RdpSession.Patience = TimeSpan.FromSeconds(10);
            Require(await RdpSession.WaitForClosedAsync(TimeSpan.FromSeconds(60)), "The closed sessions weren't finished");
            Require(window.StatusForTest == "CON-SQL01 is disconnected", "It must say when it is disconnected: " + window.StatusForTest);
            Require(first.IsConnected, "The other session must go on");

            _at = "closing the last tab";
            window.CloseActiveForTest();
            Require(await RdpSession.WaitForClosedAsync(TimeSpan.FromSeconds(60)), "The last session wasn't finished");
            for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using var me = Process.GetCurrentProcess();
            Console.WriteLine($"      After closing: {me.PrivateMemorySize64 / 1048576} MB, {me.HandleCount} handles, {me.Threads.Count} threads");
        }
        finally { RdpSession.Patience = TimeSpan.FromSeconds(10); MainWindow.RealSessionsInDemo = false; if (!closeRcm) { window.CloseTabsForTest(); window.Hide(); } }
    }

    /// <summary>Ends the user's session on this build machine, so the next one is a whole new sign-in.</summary>
    private static void SignOut(string user)
    {
        using var end = Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -Command \"quser {user} 2>$null | Select-Object -Skip 1 | ForEach-Object {{ if ($_ -match '\\s(\\d+)\\s+(Active|Disc)') {{ logoff $Matches[1] }} }}\"") { UseShellExecute = false });
        end!.WaitForExit(30000);
    }

    private static async Task RdpWrongPasswordAsync(string user)
    {
        var session = new RdpSession(new Server { CustomerId = "c", Name = "self", Address = "rcm-self.test" }, Someone);
        var window = Host(session);
        var ended = "";
        session.Event += what => ended = what;
        await session.StartAsync(new SignIn(user, Environment.MachineName, false, false), new Secret("wrong-password"));
        try { await WaitFor(() => ended != "", "Still waiting", 40); }
        catch (TimeoutException) { SaveScreen("rdp-wrong"); throw; }
        Require(session.Message.Contains("password"), "It must say why: " + session.Message);
        Require(ended == "not connected" && !session.IsConnected, "It must not connect");
        Console.WriteLine("      It says: " + session.Message);
        session.Close();
        window.Close();
    }

    private static async Task SshSessionAsync(string user, string password)
    {
        var server = new Server { CustomerId = "c", Name = "self", Address = "127.0.0.1", Protocol = Protocol.Ssh };
        var asked = "";
        var session = new SshSession(server, Someone with { Type = AccountType.SshPassword }, (_, key) => { asked = key; return Task.FromResult(true); });
        var output = new StringBuilder();
        session.Output += text => { lock (output) output.Append(text); };
        var window = Host(session);
        await session.StartAsync(new SignIn(user, "", false, false), new Secret(password));
        Require(session.IsConnected, "No SSH sign-in. " + session.Message);
        Require(asked.Length > 20, "A new host key must be shown");
        _hostKey = asked;
        await Task.Delay(1500);
        session.Send("echo rcm-%USERNAME%-ok\r");
        await WaitFor(() => { lock (output) return output.ToString().Contains($"rcm-{user}-ok", StringComparison.OrdinalIgnoreCase); }, "The command gave no answer");
        SaveScreen("ssh");
        var before = session.Size;
        window.Width = 760;
        await WaitFor(() => session.Size != before, "The terminal didn't follow the window");
        Require(session.IsConnected, "The resize ended the session");
        session.Close();
        window.Close();
    }

    private static async Task SshChangedKeyAsync(string user, string password)
    {
        var server = new Server { CustomerId = "c", Name = "self", Address = "127.0.0.1", Protocol = Protocol.Ssh, HostKey = "another key" };
        var asked = false;
        var session = new SshSession(server, Someone with { Type = AccountType.SshPassword }, (_, _) => { asked = true; return Task.FromResult(true); });
        var window = Host(session);
        await session.StartAsync(new SignIn(user, "", false, false), new Secret(password));
        Require(!session.IsConnected && !asked, "A changed key must stop the connection without asking");
        session.Close();
        window.Close();
    }
}
