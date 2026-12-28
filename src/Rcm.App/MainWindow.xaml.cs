using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Rcm.App.Sessions;
using Rcm.Core;
using Rcm.Keeper;

namespace Rcm.App;

/// <summary>A line in the tree: a customer, a folder, a server or an account.</summary>
public sealed class Node
{
    public required string Name { get; init; }
    public required string Icon { get; init; }
    public required Brush Color { get; init; }
    public string Note { get; init; } = "";
    public FontWeight Weight { get; init; } = FontWeights.Normal;
    public bool IsExpanded { get; set; }
    public ObservableCollection<Node> Children { get; } = [];
    public required string CustomerId { get; init; }
    public string? FolderId { get; init; }
    public Server? Server { get; init; }
    public Account? Account { get; init; }

    /// <summary>The group at the top. It belongs to no environment.</summary>
    public bool IsFavorites { get; init; }
}

public partial class MainWindow : Window
{
    private static readonly TimeSpan LockAfter = TimeSpan.FromMinutes(15);
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x0F, 0x76, 0x6E), Color.FromRgb(0xB4, 0x53, 0x09), Color.FromRgb(0x6D, 0x3F, 0xB0), Color.FromRgb(0x1F, 0x63, 0xA8),
        Color.FromRgb(0xA1, 0x2A, 0x5E), Color.FromRgb(0x4D, 0x6B, 0x1E), Color.FromRgb(0x8A, 0x3B, 0x12), Color.FromRgb(0x33, 0x5C, 0x81)
    ];

    private sealed class Tab
    {
        public required Session Session { get; set; }
        public required string Customer { get; init; }
        public required Brush Color { get; init; }
    }

    private readonly bool _demo;
    private readonly UnlockPanel _unlock = new();
    private readonly List<Tab> _tabs = [];
    private readonly HashSet<string> _expanded = [FavoritesKey];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private const string FavoritesKey = "favorites";
    private readonly HelloCheck _hello;
    private readonly Favorites _favorites;
    private DateTime _synced;
    private IVaultStore? _store;
    private VaultSnapshot _vault = VaultSnapshot.Empty;
    private SignInWizard? _wizard;
    private Tab? _active;
    private ContextMenu? _menu;
    private bool _accounts, _unlocking, _wasLocked;

    public MainWindow(bool demo)
    {
        _demo = demo;
        _hello = new HelloCheck(demo ? null : AppPaths.Hello);
        _favorites = new Favorites(demo ? null : AppPaths.Favorites);
        _offline = new OfflineCopy(demo ? null : AppPaths.Offline, WindowsProtection.Protect, WindowsProtection.Unprotect);
        _display = new DisplayChoices(demo ? null : AppPaths.Display);
        InitializeComponent();
        SetUpUpdates();
        SetUpHelp();
        SetUpView();
        Lock.Children.Add(_unlock);
        ShowMode(false);
        SetLocked(true);
        _clock.Tick += async (_, _) => await OnClockAsync();
        SystemEvents.SessionSwitch += OnWindowsSessionSwitch;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); e.Handled = true; } };
        Loaded += async (_, _) => { _clock.Start(); await UnlockAsync(); };
        Closing += OnClosing;
    }

    // ---- Unlock and lock -------------------------------------------------------------------

    private bool _triedPersonal;

    private async Task UnlockAsync()
    {
        if (_unlocking || _store is not null) return;
        _unlocking = true;
        try
        {
            var note = "";
            while (_store is null)
            {
                try
                {
                    if (_demo && _wasLocked) await _unlock.AskAsync(new Prompt("RCM is locked", "Your sessions stay connected. This is the demo, so there is no sign-in.", false, false, "Unlock"), CancellationToken.None);
                    if (_demo) { _store = await MemoryStore.CreateDemoAsync(); break; }
                    _wizard ??= new SignInWizard(_unlock, AppPaths.Settings);
                    DropExpiredCopy();
                    var (email, region) = await _wizard.AskAsync(note, _offline.CanOpen(DateTime.UtcNow) ? $"Work offline  (copy from {When(_offline.SavedAt)})" : null);
                    if (email == "") { note = ""; _store = await OpenOfflineAsync(); continue; }
                    _store = await KeeperSignIn.SignInAsync(email, region, AppPaths.Settings, _unlock, () => new WindowInteropHelper(this).Handle);
                }
                catch (Exception e) { note = e.Message + "\n\n"; SessionLog.Write("sign-in failed", null, null, $"{e.GetType().Name}: {e.Message}"); }
            }
            _unlock.ShowProgress("Reading environments, servers and accounts…");
            FollowKeeper();
            await ReloadAsync();
            SetLocked(false);
            _ = OnClockAsync();
            SessionLog.Write("unlocked", null, null);
            var firstTime = _wizard is { IsNewPc: true } && _vault.Customers.Count == 0;
            // Somebody who got access to servers, but has no login for them yet.
            var needsLogin = _wizard is { IsNewPc: true } && _vault.Servers.Count > 0 && _vault.Accounts.All(a => a.IsDelegated);
            _wizard?.Done();
            var started = false;
            if (Offline is null) StartSetup(ref started);
            if (Offline is not null) { /* Nothing can be changed, so nothing is offered. */ }
            else if (started) { /* Pro is setting up the environment in a file. */ }
            else if (!_triedPersonal && OwnLogins.MovedByItself(_vault) is { Count: > 0 } mine)
            {
                _triedPersonal = true;
                _ = Dispatcher.BeginInvoke(async () => await TryAsync(() => MoveToOwnVaultAsync(mine)));
            }
            else if (needsLogin) _ = Dispatcher.BeginInvoke(async () => await TryAsync(() => OwnLoginAsync(null)));
            else if (firstTime)
                _ = Dispatcher.BeginInvoke(async () => { if (ReadyForm(this).ShowDialog() == true) await TryAsync(() => SetUpEnvironmentAsync(null)); });
        }
        catch (Exception e)
        {
            await DropStoreAsync();
            SessionLog.Write("unlock failed", null, null, e.GetType().Name);
            await _unlock.AskAsync(new Prompt("The vault couldn't be read", e.Message, false, false, "Try again"), CancellationToken.None);
            _ = Dispatcher.BeginInvoke(async () => await UnlockAsync());
        }
        finally { _unlocking = false; }
    }

    /// <summary>The end of the setup, when the vault has no environments yet.</summary>
    internal static FormDialog ReadyForm(Window? owner)
    {
        var form = new FormDialog(owner, "RCM is ready", "Add my first environment", () => { });
        form.Note("You are signed in, and your vault has no environments yet.");
        form.Note("RCM creates the folders in Keeper for you. You can also do it later with Add, or import from Rocket there.");
        return form;
    }

    private async Task LockAsync()
    {
        if (_store is null) return;
        _wasLocked = true;
        _hello.Forget();
        SetLocked(true);
        if (_menu is not null) _menu.IsOpen = false;
        if (_secured is not null) _secured.IsOpen = false;
        foreach (var dialog in OwnedWindows.Cast<Window>().ToList()) dialog.Close();
        _vault = VaultSnapshot.Empty;
        Tree.ItemsSource = null;
        await DropStoreAsync();
        WindowsSecurity.ReleaseMemory();
        SessionLog.Write("locked", null, null);
        await UnlockAsync();
    }

    private async Task DropStoreAsync()
    {
        var store = _store;
        _store = null;
        if (store is not null) await store.DisposeAsync();
    }

    private void SetLocked(bool locked)
    {
        CloseList();
        Lock.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        Work.IsEnabled = !locked;
        // Remote screens are native windows and would show through the lock screen, so hide them. They stay connected.
        Work.Visibility = locked ? Visibility.Hidden : Visibility.Visible;
    }

    private async Task OnClockAsync()
    {
        if (_store is null) return;
        var left = LockAfter - WindowsSecurity.IdleTime();
        if (left <= TimeSpan.Zero) await LockAsync();
        else
        {
            LockText.Text = $"Locks in {Math.Ceiling(left.TotalMinutes)} min";
            await CheckReachableAsync();
            await CheckForUpdateAsync(false);
        }
    }

    private void OnWindowsSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.BeginInvoke(async () => await LockAsync());
    }

    private async void OnLock(object sender, RoutedEventArgs e) => await LockAsync();

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var open = _tabs.Count(t => t.Session.IsConnected);
        if (open > 0 && !App.IsAutomaticCheck && MessageBox.Show(this, $"{open} connected session(s) will be closed. Programs on the servers keep running.", "Close RCM?", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
        {
            e.Cancel = true;
            StartAfterExit = null;
            return;
        }
        SystemEvents.SessionSwitch -= OnWindowsSessionSwitch;
        _clock.Stop();
        foreach (var tab in _tabs) tab.Session.Close();
        if (_store is null && _tabs.Count == 0) return;
        // Disconnect from the servers and sign out of Keeper before the program ends.
        e.Cancel = true;
        Hide();
        await RdpSession.WaitForDisconnectedAsync(TimeSpan.FromSeconds(5));
        try { await DropStoreAsync().WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
        _store = null;
        _tabs.Clear();
        Application.Current.Shutdown();
    }

    // ---- The tree --------------------------------------------------------------------------

    /// <param name="full">Reads everything again, not only what is new.</param>
    private async Task ReloadAsync(bool full = false)
    {
        if (_store is null) return;
        try { _vault = await _store.LoadAsync(full); }
        catch (Exception) { ShowSecured(false); throw; }
        _synced = Offline?.SavedAt.ToLocalTime() ?? DateTime.Now;
        ShowSecured(true);
        BuildTree();
        StatusText.Text = $"{_store.SignedInAs}     {_vault.Customers.Count} environments, {_vault.Servers.Count} servers, {_vault.Accounts.Count} accounts" + (Offline is not null ? "     Offline: nothing can be changed" : _demo ? "     Demo: nothing is saved" : "");
        await SaveOfflineAsync();
    }

    private Brush ColorOf(string customerId)
    {
        var index = _vault.Customers.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList().FindIndex(c => c.Id == customerId);
        return new SolidColorBrush(Palette[Math.Max(index, 0) % Palette.Length]);
    }

    private void BuildTree()
    {
        foreach (var node in Flatten(Tree.ItemsSource as IEnumerable<Node> ?? []).Where(n => n.Server is null && n.Account is null))
        {
            // Tier 1 has the same id as its customer.
            var key = node.FolderId ?? "customer " + node.CustomerId;
            if (Search.Text.Trim() == "") { if (node.IsExpanded) _expanded.Add(key); else _expanded.Remove(key); }
        }
        var query = Search.Text.Trim();
        bool Hit(params string[] texts) => query == "" || texts.Any(t => t.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        var ink = (Brush)FindResource("Quiet");
        var roots = new List<Node>();
        if (!_accounts && query == "" && _favorites.In(_vault) is { Count: > 0 } favorites)
        {
            var top = new Node { Name = "Favorites", Icon = "\uE734", Color = ink, Weight = FontWeights.SemiBold, CustomerId = "", FolderId = FavoritesKey, IsFavorites = true, IsExpanded = _expanded.Contains(FavoritesKey) };
            foreach (var s in favorites)
                top.Children.Add(new Node { Name = s.Name, Icon = s.Protocol == Protocol.Ssh ? "\uE756" : "\uE7F4", Color = ColorOf(s.CustomerId), Note = _vault.Customers.FirstOrDefault(c => c.Id == s.CustomerId)?.Name ?? "", CustomerId = s.CustomerId, FolderId = s.FolderId, Server = s });
            roots.Add(top);
        }
        foreach (var customer in _vault.Customers.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var color = ColorOf(customer.Id);
            var all = Hit(customer.Name);
            var only = Folders.OnlyTier(customer.Id, _vault);

            void Fill(Node parent, string? folderId)
            {
                foreach (var folder in _vault.Folders.Where(f => f.CustomerId == customer.Id && f.ParentId == folderId && f.Id != only?.Id && !Folders.IsLeftover(f, _vault)).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    var node = new Node { Name = folder.Name, Icon = "\uE8B7", Color = color, CustomerId = customer.Id, FolderId = folder.Id, IsExpanded = query != "" || _expanded.Contains(folder.Id) };
                    Fill(node, folder.Id);
                    if (node.Children.Count > 0 || (query == "" && !_accounts)) parent.Children.Add(node);
                }
                if (_accounts)
                    foreach (var a in _vault.Accounts.Where(a => a.CustomerId == customer.Id && a.FolderId == folderId && (all || Hit(a.Name, a.UserName))).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
                        parent.Children.Add(new Node { Name = a.Name, Icon = "\uE8D7", Color = ink, Note = Describe(a), CustomerId = customer.Id, FolderId = folderId, Account = a });
                else
                    foreach (var s in _vault.Servers.Where(s => s.CustomerId == customer.Id && s.FolderId == folderId && (all || Hit(s.Name, s.Address))).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
                        parent.Children.Add(new Node { Name = s.Name, Icon = s.Protocol == Protocol.Ssh ? "\uE756" : "\uE7F4", Color = ink, Note = s.Protocol == Protocol.Ssh ? "SSH" : "", CustomerId = customer.Id, FolderId = folderId, Server = s });
            }

            var root = new Node { Name = customer.Name, Icon = "\uE8B7", Color = color, Weight = FontWeights.SemiBold, CustomerId = customer.Id, IsExpanded = query != "" || _expanded.Contains("customer " + customer.Id) };
            Fill(root, null);
            if (only is not null) Fill(root, only.Id);
            if (root.Children.Count > 0 || all) roots.Add(root);
        }
        Tree.ItemsSource = roots;
    }

    private static IEnumerable<Node> Flatten(IEnumerable<Node> nodes) => nodes.SelectMany(n => Flatten(n.Children).Prepend(n));

    internal void ExpandAll() { foreach (var c in _vault.Customers) _expanded.Add("customer " + c.Id); foreach (var f in _vault.Folders) _expanded.Add(f.Id); Tree.ItemsSource = null; BuildTree(); }

    private static string Describe(Account account) => Describe(account.Type) + (account switch
    {
        { IsDelegated: true } => ", shared with me",
        { IsOwn: false } => ", in the environment's folder",
        _ => (account.IsShared ? ", shared" : ", personal") + (account.IsMyDefault ? ", my default" : ""),
    });

    private static string Describe(AccountType type) => type switch
    {
        AccountType.ActiveDirectory => "AD", AccountType.EntraId => "Entra web", AccountType.Local => "Local", AccountType.SshKey => "SSH key", _ => "SSH password"
    };

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        BuildTree();
    }

    private void ShowMode(bool accounts)
    {
        _accounts = accounts;
        ServersButton.Style = (Style)FindResource(accounts ? "Base" : "Primary");
        AccountsButton.Style = (Style)FindResource(accounts ? "Primary" : "Base");
        BuildTree();
    }

    internal void OnShowServers(object? sender, RoutedEventArgs? e) => ShowMode(false);
    internal void OnShowAccounts(object? sender, RoutedEventArgs? e) => ShowMode(true);

    private void OnSync(object sender, RoutedEventArgs e) => OpenMenu(SyncMenu(), SyncButton);

    internal ContextMenu SyncMenu()
    {
        var minutes = (int)(DateTime.Now - _synced).TotalMinutes;
        var menu = new ContextMenu { FontSize = 13, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        if (Offline is { } copy)
        {
            menu.Items.Add(new MenuItem { Header = "Offline, with the copy from " + When(copy.SavedAt), IsEnabled = false });
            menu.Items.Add(Item("Go online: sign in to Keeper", LockAsync));
            return menu;
        }
        menu.Items.Add(new MenuItem { Header = "Last synced " + (minutes < 1 ? "just now" : minutes == 1 ? "a minute ago" : minutes < 60 ? $"{minutes} minutes ago" : _synced.ToString("t")), IsEnabled = false });
        menu.Items.Add(Item("Quick sync: new changes only", () => SyncAsync(false)));
        menu.Items.Add(Item("Full sync: read everything again", () => SyncAsync(true)));
        var offline = Item("Work offline…", OfflineAsync);
        offline.IsChecked = _store is { } store && _offline.IsOnFor(store);
        menu.Items.Add(offline);
        return menu;
    }

    internal async Task SyncAsync(bool full)
    {
        (Cursor, SyncButton.IsEnabled, StatusText.Text) = (Cursors.Wait, false, full ? "Reading everything from Keeper…" : "Getting changes from Keeper…");
        try { await ReloadAsync(full); }
        catch (Exception) { StatusText.Text = "The sync didn't finish"; throw; }
        finally { (Cursor, SyncButton.IsEnabled) = (null, true); }
    }

    internal void ToggleFavorite(Server server) { _favorites.Toggle(server); BuildTree(); }

    private async void OnTreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (NodeAt(e.OriginalSource) is { Server: not null } or { Account: not null }) await OpenAsync((Node)Tree.SelectedItem);
    }

    private async void OnTreeKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Tree.SelectedItem is Node node) { e.Handled = true; await OpenAsync(node); }
        if (e.Key == Key.Apps && Tree.SelectedItem is Node selected) { e.Handled = true; OpenMenu(MenuFor(selected)); }
    }

    private Task OpenAsync(Node node) => node.Server is { } server ? TryAsync(() => ConnectDefaultAsync(server)) : node.Account is { } account ? TryAsync(() => EditAccountAsync(account)) : Task.CompletedTask;

    private static Node? NodeAt(object source)
    {
        var element = source as DependencyObject;
        while (element is not null and not TreeViewItem) element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return (element as TreeViewItem)?.DataContext as Node;
    }

    private void OnTreeRightClick(object sender, MouseButtonEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null and not TreeViewItem) element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        if (element is not TreeViewItem { DataContext: Node node } item) return;
        item.IsSelected = true;
        e.Handled = true;
        OpenMenu(MenuFor(node));
    }

    // ---- Menus -----------------------------------------------------------------------------

    private void OpenMenu(ContextMenu menu, UIElement? target = null)
    {
        _menu = menu;
        menu.PlacementTarget = target ?? this;
        menu.IsOpen = true;
    }

    private MenuItem Item(string text, Func<Task> action, bool bold = false)
    {
        var item = new MenuItem { Header = new TextBlock { Text = text }, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        item.Click += async (_, _) => await TryAsync(action);
        return item;
    }

    internal ContextMenu MenuFor(Node node)
    {
        var menu = new ContextMenu { FontSize = 13 };
        if (node.IsFavorites) menu.Items.Add(new MenuItem { Header = "Right-click a server to add or remove it.", IsEnabled = false });
        else if (node.Server is { } server)
        {
            var standard = Rules.DefaultAccount(server, _vault);
            if (standard is not null) menu.Items.Add(Item($"Connect as {standard.Name}", () => ConnectAsync(server, standard), true));
            if (Rules.AccountsFor(server, _vault).Count > 0) menu.Items.Add(ConnectAsMenu("Connect as", server, (account, secret) => ConnectAsync(server, account, secret)));
            menu.Items.Add(Item(EnterText, () => EnterAccountAsync(server, (account, secret) => ConnectAsync(server, account, secret))));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(_favorites.Contains(server) ? "Remove from favorites" : "Add to favorites", () => { ToggleFavorite(server); return Task.CompletedTask; }));
            menu.Items.Add(Item("Properties…", () => EditServerAsync(server)));
            menu.Items.Add(MoveMenu(Folders.TargetsFor(server, _vault), target => Folders.MoveAsync(Store, server, target, _vault)));
            menu.Items.Add(Item("Delete…", () => DeleteAsync(server.Name, "server", store => store.DeleteServerAsync(server.Id))));
        }
        else if (node.Account is { } account)
        {
            if (account.IsDelegated) { menu.Items.Add(new MenuItem { Header = "Shared with you. Only its owner can change it.", IsEnabled = false }); return menu; }
            menu.Items.Add(Item("Properties…", () => EditAccountAsync(account), true));
            if (account.IsOwn) AddSharing(menu, account);
            else menu.Items.Add(Item("Make it personal…", () => MakePersonalAsync([account])));
            menu.Items.Add(Item("Delete…", () => DeleteAsync(account.Name, "account", store => store.DeleteAccountAsync(account.Id))));
        }
        else
        {
            AddCreateItems(menu, node);
            if ((node.FolderId is null ? Folders.OnlyTier(node.CustomerId, _vault) : _vault.Folders.FirstOrDefault(f => f.Id == node.FolderId)) is { } folder)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Default account…", async () =>
                {
                    if (Dialogs.FolderDefault(this, node.FolderId is null ? folder with { Name = node.Name } : folder, _vault) is { } chosen) await ChangeAsync(() => Folders.SetDefaultAsync(Store, folder, chosen.AccountId, chosen.Replace, _vault));
                }));
                if (!folder.IsTier)
                {
                    menu.Items.Add(Item("Rename…", async () =>
                    {
                        if (Dialogs.AskName(this, "Rename folder", "Folder name", folder.Name, "Save") is { } name && name != folder.Name) await ChangeAsync(() => Folders.RenameAsync(Store, folder, name, _vault));
                    }));
                    menu.Items.Add(MoveMenu(Folders.TargetsFor(folder, _vault), target => Folders.MoveAsync(Store, folder, target, _vault)));
                }
            }
            if (node.FolderId is null)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("My login…", () => OwnLoginAsync(node.CustomerId)));
                AddSharing(menu, _vault.Customers.First(c => c.Id == node.CustomerId));
                if (OwnLogins.InFolder(_vault, node.CustomerId) is { Count: > 0 } there) menu.Items.Add(Item("Make accounts personal…", () => MakePersonalAsync(there)));
                menu.Items.Add(HelloMenu(node.CustomerId));
                menu.Items.Add(Item("Add from a list…", () => SetUpEnvironmentAsync(_vault.Customers.First(c => c.Id == node.CustomerId))));
                menu.Items.Add(Item("Import from CSV…", () => ImportCsvAsync(node.Name)));
                // Also when an earlier attempt stopped halfway, with a Tier 1 folder still inside Tier 1.
                if (_vault.Folders.All(f => f.Id != node.CustomerId) || _vault.Folders.Any(f => f.CustomerId == node.CustomerId && f.ParentId == node.CustomerId && f.Name == Environments.Tier1Folder))
                    menu.Items.Add(Item("Arrange in Keeper…", () => ArrangeAsync(_vault.Customers.First(c => c.Id == node.CustomerId))));
            }
        }
        return menu;
    }

    private MenuItem MoveMenu(IReadOnlyList<MoveTarget> targets, Func<string?, Task> move)
    {
        var menu = new MenuItem { Header = "Move to", IsEnabled = targets.Count > 0 };
        foreach (var target in targets)
            menu.Items.Add(Item(target.Path, async () =>
            {
                if (target.FolderId is { } open) _expanded.Add(open);
                await ChangeAsync(() => move(target.FolderId));
            }));
        return menu;
    }

    /// <summary>Shows what is stored afterwards, also when only a part of the change was made.</summary>
    private async Task ChangeAsync(Func<Task> change)
    {
        Cursor = Cursors.Wait;
        try { await change(); }
        finally
        {
            Cursor = null;
            if (_store is not null) await ReloadAsync();
        }
    }

    private const string EnterText = "Enter user name and password…";

    private async Task EnterAccountAsync(Server server, Func<Account, Secret?, Task> connect)
    {
        // Most people sign in to Windows servers with the email they also use for Keeper.
        var (ssh, first) = (server.Protocol == Protocol.Ssh, Rules.AccountsFor(server, _vault).Count == 0);
        var empty = new Account { CustomerId = server.CustomerId, Name = "", UserName = ssh ? "" : Store.SignedInAs, Type = ssh ? AccountType.SshPassword : AccountType.ActiveDirectory, IsOwn = first, IsMyDefault = first };
        if (Dialogs.SignIn(this, server, empty) is { } entered) await connect(entered.Account, entered.Secret ?? new Secret(null));
    }

    private MenuItem ConnectAsMenu(string text, Server server, Func<Account, Secret?, Task> connect)
    {
        var menu = new MenuItem { Header = text };
        foreach (var account in Rules.AccountsFor(server, _vault)) menu.Items.Add(Item($"{account.Name}   {Describe(account)}", () => connect(account, null)));
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item(EnterText, () => EnterAccountAsync(server, connect)));
        return menu;
    }

    private void AddCreateItems(ItemsControl menu, Node node)
    {
        menu.Items.Add(Item("New server…", () => EditServerAsync(new Server { CustomerId = node.CustomerId, FolderId = node.FolderId, Name = "", Address = "" })));
        menu.Items.Add(Item("New account…", () => EditAccountAsync(new Account { CustomerId = node.CustomerId, FolderId = node.FolderId, Name = "", UserName = "", IsOwn = true })));
        menu.Items.Add(Item("New folder…", async () =>
        {
            if (Dialogs.AskName(this, "New folder", "Folder name") is not { } name) return;
            await Store.CreateFolderAsync(node.CustomerId, node.FolderId, name);
            await ReloadAsync();
        }));
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var selected = Tree.SelectedItem is Node { IsFavorites: false } chosen ? chosen : null;
        if (selected is { } node) { AddCreateItems(menu, node); menu.Items.Add(new Separator()); }
        menu.Items.Add(Item("My login…", () => OwnLoginAsync(selected?.CustomerId)));
        if (OwnLogins.InFolder(_vault) is { Count: > 0 } there) menu.Items.Add(Item($"Make all {there.Count} accounts personal…", () => MakePersonalAsync(there)));
        menu.Items.Add(Item("New environment…", () => SetUpEnvironmentAsync(null)));
        menu.Items.Add(Item("Import from CSV…", () => ImportCsvAsync(null)));
        menu.Items.Add(Item("Import from Rocket…", ImportAsync));
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        OpenMenu(menu, AddButton);
    }

    // ---- Changes ---------------------------------------------------------------------------

    private IVaultStore Store => _store ?? throw new RuleException("RCM is locked.");

    private async Task TryAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e)
        {
            if (e is not RuleException) SessionLog.Write("error", null, null, e.GetType().Name);
            MessageBox.Show(this, e.Message, "RCM", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task SetUpEnvironmentAsync(Customer? existing)
    {
        Task<(IReadOnlyList<Team> Teams, string Note)>? reading = null;
        ReadTeams(ref reading);
        (IReadOnlyList<Team>? teams, var note) = reading is null ? (null, "") : await reading;
        if (Dialogs.SetUpEnvironment(this, existing, _vault, teams, note) is { } plan) await CreateEnvironmentAsync(plan, existing);
    }

    // Pro fills these in. Community has no such part, and shows nothing about sharing.
    partial void StartSetup(ref bool started);
    partial void AddSharing(ContextMenu menu, Account account);
    partial void AddSharing(ContextMenu menu, Customer customer);
    partial void ReadTeams(ref Task<(IReadOnlyList<Team> Teams, string Note)>? reading);

    private async Task ArrangeAsync(Customer customer)
    {
        if (MessageBox.Show(this, $"Arrange {customer.Name} in Keeper like this?\n\nENVIRONMENTS\n    {customer.Name}\n        {TierLayout.Tier1Name(customer.Name)}  (shared)\n        {TierLayout.Tier0Name(customer.Name)}  (shared)\n\n"
            + "Servers, accounts and passwords are kept, and so is everyone's access. The records \"RCM settings\" are removed.", "RCM", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await ChangeAsync(() => Store.ArrangeAsync(customer));
    }

    private async Task CreateEnvironmentAsync(EnvironmentPlan plan, Customer? existing)
    {
        Cursor = Cursors.Wait;
        try
        {
            var result = await Environments.CreateAsync(Store, plan, existing, new Progress<string>(text => StatusText.Text = text));
            _expanded.Add("customer " + result.Customer.Id);
            SessionLog.Write("environment set up", null, null);
            await ReloadAsync();
            if (!App.IsAutomaticCheck) MessageBox.Show(this, $"{result.Customer.Name} is ready. Added {result.Servers} servers and {result.Accounts} accounts. {result.AlreadyThere} were already there."
                + (result.NeedPassword.Count > 0 ? "\n\nEnter the password or key under Accounts for: " + string.Join(", ", result.NeedPassword) : ""), "RCM");
        }
        catch (Exception e)
        {
            // Show what was created, so the user can continue from there.
            if (_store is not null) await ReloadAsync();
            throw new RuleException(e.Message + "\n\nIf the environment is already in the list, right-click it and choose \"Add from a list\" to finish. Nothing is added twice.");
        }
        finally { Cursor = null; }
    }

    private async Task EditServerAsync(Server server)
    {
        if (Dialogs.Edit(this, server, _vault) is not { } edited) return;
        await Store.SaveServerAsync(edited);
        await ReloadAsync();
    }

    private async Task EditAccountAsync(Account account)
    {
        if (account.IsDelegated) throw new RuleException($"{account.Name} is shared with you. Only its owner can change it.");
        if (Dialogs.Edit(this, account) is not { } edited) return;
        if (account.ConfirmEachUse && !edited.Account.ConfirmEachUse && !await ConfirmAsync($"Stop asking for Windows Hello for {account.Name}")) throw new RuleException("You didn't confirm, so nothing was saved.");
        if (edited.Account.IsOwn) await OwnLogins.SaveAsync(Store, edited.Account, edited.Secret, _vault);
        else await Store.SaveAccountAsync(edited.Account, edited.Secret);
        SessionLog.Write(edited.Secret is null ? "account saved" : "account saved with new secret", null, edited.Account);
        await ReloadAsync();
    }

    private async Task OwnLoginAsync(string? customerId)
    {
        if (_vault.Customers.Count == 0) throw new RuleException("There are no environments yet.");
        if (Dialogs.OwnLogin(this, Store.SignedInAs, _vault, customerId) is not { } entered) return;
        try
        {
            foreach (var login in entered.Logins)
            {
                await OwnLogins.SaveAsync(Store, login, entered.Secret, _vault);
                SessionLog.Write("own login saved", null, login);
            }
        }
        finally { if (_store is not null) await ReloadAsync(); }
    }

    private async Task MakePersonalAsync(IReadOnlyList<Account> accounts)
    {
        var what = accounts.Count == 1 ? accounts[0].Name : $"{accounts.Count} accounts";
        if (MessageBox.Show(this, $"Make {what} personal?\n\nRCM moves them from the environment's folder to your own Keeper vault. Your servers keep using them. Everybody else with access to the environment loses them." + (Edition.IsPro ? " Afterwards you can share a single account with the people who need it." : ""),
                "RCM", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await MoveToOwnVaultAsync(accounts);
    }

    private async Task MoveToOwnVaultAsync(IReadOnlyList<Account> accounts)
    {
        Cursor = Cursors.Wait;
        var done = 0;
        try { done = await OwnLogins.MakePersonalAsync(Store, accounts, _vault, new Progress<string>(step => StatusText.Text = $"Moving {step}…")); }
        finally { Cursor = null; if (_store is not null) await ReloadAsync(); }
        StatusText.Text = $"{done} accounts are now personal, in your own Keeper vault";
        SessionLog.Write("accounts made personal", null, null, done.ToString());
    }

    private async Task DeleteAsync(string name, string kind, Func<IVaultStore, Task> delete)
    {
        if (MessageBox.Show(this, $"Delete the {kind} {name}?", "RCM", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await delete(Store);
        await ReloadAsync();
    }

    /// <param name="environment">Where servers go that don't have an environment in the file.</param>
    private async Task ImportCsvAsync(string? environment)
    {
        var dialog = new OpenFileDialog { Title = "Choose a CSV file with servers", Filter = "CSV file (*.csv)|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        byte[] bytes;
        try { bytes = await System.IO.File.ReadAllBytesAsync(dialog.FileName); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { throw new RuleException("The file couldn't be read. Close it in Excel and try again."); }
        var file = CsvImport.Read(CsvImport.Decode(bytes), environment);
        if (Dialogs.ChooseImport(this, file, _vault, true) is not { } choice) return;
        Cursor = Cursors.Wait;
        ImportResult result;
        try { result = await RocketImport.ImportAsync(Store, choice.Chosen, new Progress<string>(step => StatusText.Text = $"Importing {step}…")); }
        finally { Cursor = null; if (_store is not null) await ReloadAsync(); }
        MessageBox.Show(this, $"Added {result.Servers} servers.\n\n{RocketImport.Report(choice.All, file.Skipped, _vault, "the file")}", "Import from CSV");
    }

    private async Task ImportAsync()
    {
        var dialog = new OpenFileDialog { Title = "Choose the Rocket export", Filter = "Rocket export (*.rde)|*.rde" };
        if (dialog.ShowDialog(this) != true) return;
        RocketFile file;
        using (var stream = dialog.OpenFile()) file = RocketImport.Read(stream);
        if (Dialogs.ChooseImport(this, file, _vault) is not { } choice) return;
        Cursor = Cursors.Wait;
        ImportResult result;
        try { result = await RocketImport.ImportAsync(Store, choice.Chosen, new Progress<string>(step => StatusText.Text = $"Importing {step}…")); }
        finally { Cursor = null; if (_store is not null) await ReloadAsync(); }
        MessageBox.Show(this, $"Added {result.Servers} servers and {result.Accounts} accounts.\n\n{RocketImport.Report(choice.All, file.Skipped, _vault)}", "Import from Rocket");
    }

    // ---- Sessions --------------------------------------------------------------------------

    private Task ConnectDefaultAsync(Server server)
    {
        if (Rules.DefaultAccount(server, _vault) is { } account) return ConnectAsync(server, account);
        if (Rules.AccountsFor(server, _vault).Count == 0) return EnterAccountAsync(server, (chosen, secret) => ConnectAsync(server, chosen, secret));
        var menu = new ContextMenu { FontSize = 13 };
        var choices = ConnectAsMenu("", server, (chosen, secret) => ConnectAsync(server, chosen, secret));
        while (choices.Items.Count > 0) { var item = choices.Items[0]; choices.Items.RemoveAt(0); menu.Items.Add(item); }
        OpenMenu(menu);
        return Task.CompletedTask;
    }

    private async Task ConnectAsync(Server server, Account account, Secret? entered = null, Tab? replace = null)
    {
        _ = Store; // Nothing connects while RCM is locked.
        server = _vault.Servers.FirstOrDefault(s => s.Id == server.Id) ?? server;
        var signIn = Rules.Prepare(server, account);
        if (_hello.IsNeeded(account))
        {
            if (!await ConfirmAsync($"Use {account.Name} on {server.Name}")) throw new RuleException("You didn't confirm, so the account wasn't used.");
            _hello.Confirmed(account.CustomerId);
        }
        var secret = entered ?? (signIn.UseEntra ? new Secret(null) : await Store.GetSecretAsync(account.Id));
        if (secret.IsEmpty && !signIn.UseEntra)
        {
            if (Dialogs.SignIn(this, server, account) is not { } typed) return;
            (account, secret) = (typed.Account, typed.Secret ?? new Secret(null));
            signIn = Rules.Prepare(server, account);
        }
        _ = Store; // RCM may have locked while Windows Hello or the vault was waiting.

        Session session = _demo && !RealSessionsInDemo ? new DemoSession(server, account)
            : server.Protocol == Protocol.Ssh ? new SshSession(server, account, TrustHostKeyAsync) : new RdpSession(server, account);
        session.Event += what => SessionLog.Write(what, server, account);
        session.Changed += UpdateSessionBar;
        session.Notice += text => StatusText.Text = text;
        session.SetScreenSize(_display.For(server));
        if (entered is not null && account is { Id: "", IsOwn: true })
        {
            // Only when the server has accepted it, so a mistyped password is never remembered.
            var (login, saved) = (account, false);
            session.Changed += () =>
            {
                if (saved || !session.IsConnected || _store is null || Offline is not null) return;
                saved = true;
                _ = TryAsync(async () => { await OwnLogins.SaveAsync(Store, login, secret, _vault); SessionLog.Write("own login saved", null, login); await ReloadAsync(); });
            };
        }
        Tab tab;
        if (replace is not null && _tabs.Contains(replace))
        {
            tab = replace;
            Sessions.Children.Remove(tab.Session);
            tab.Session.Close();
            tab.Session = session;
        }
        else
        {
            tab = new Tab { Session = session, Customer = _vault.Customers.FirstOrDefault(c => c.Id == server.CustomerId)?.Name ?? "", Color = ColorOf(server.CustomerId) };
            _tabs.Add(tab);
        }
        Sessions.Children.Add(session);
        Activate(tab);
        SessionLog.Write("connecting", server, account);
        try { await session.StartAsync(signIn, secret); }
        catch (Exception) { if (_tabs.Contains(tab) && tab.Session == session) CloseTab(tab); throw; }
    }

    /// <summary>Windows Hello, or else the master password. A yes from before RCM was locked doesn't count.</summary>
    private async Task<bool> ConfirmAsync(string what)
    {
        var store = Store;
        var confirmed = await WindowsSecurity.ConfirmAsync(new WindowInteropHelper(this).Handle, what)
            || (ReferenceEquals(store, _store) && Dialogs.ConfirmMasterPassword(this, what, store.IsMasterPassword));
        return confirmed && ReferenceEquals(store, _store);
    }

    private static string Describe(HelloMode mode) => mode switch { HelloMode.EachTime => "Each time", HelloMode.UntilLocked => "Once until RCM locks", _ => "Never" };

    private MenuItem HelloMenu(string customerId)
    {
        MenuItem Choice(string text, string? customer, HelloMode? mode, bool chosen)
        {
            var item = Item(text, async () =>
            {
                if (_hello.IsLooser(customer, mode) && !await ConfirmAsync("Ask for Windows Hello less often")) return;
                _hello.Choose(customer, mode);
                SessionLog.Write("Windows Hello setting changed", null, null);
            });
            item.IsChecked = chosen;
            return item;
        }
        var own = _hello.ChoiceOf(customerId);
        var menu = new MenuItem { Header = "Windows Hello" };
        menu.Items.Add(Choice($"Default ({Describe(_hello.Default)})", customerId, null, own is null));
        foreach (var mode in Enum.GetValues<HelloMode>()) menu.Items.Add(Choice(Describe(mode), customerId, mode, own == mode));
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "Default for all environments" };
        foreach (var mode in Enum.GetValues<HelloMode>()) all.Items.Add(Choice(Describe(mode), null, mode, _hello.Default == mode));
        menu.Items.Add(all);
        return menu;
    }

    private async Task<bool> TrustHostKeyAsync(Server server, string fingerprint)
    {
        if (_store is null) return false;
        if (MessageBox.Show(this, $"First connection to {server.Name}.\n\nHost key (SHA-256):\n{fingerprint}\n\nCompare it with the server's own key. " + (Offline is null ? "Trust it and remember it?" : "Trust it for this connection?"), "New SSH host key",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        if (Offline is not null) return true;
        try { await Store.SaveServerAsync(server with { HostKey = fingerprint }); }
        // Somebody with read access can't save it, and is asked again next time.
        catch (Exception e) when (e is not RuleException) { SessionLog.Write("host key not saved", server, null, e.GetType().Name); }
        await ReloadAsync();
        return true;
    }

    private void Activate(Tab? tab)
    {
        _active = tab;
        // Hidden, not removed: the other sessions stay connected.
        foreach (var other in _tabs) other.Session.Visibility = other == tab ? Visibility.Visible : Visibility.Hidden;
        CloseList();
        if (tab is null) SetFullScreen(false);
        EmptyText.Visibility = tab is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateSessionBar();
        tab?.Session.FocusSession();
    }

    private void CloseTab(Tab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        _tabs.RemoveAt(index);
        Sessions.Children.Remove(tab.Session);
        tab.Session.Close();
        if (_active == tab) Activate(_tabs.Count == 0 ? null : _tabs[Math.Min(index, _tabs.Count - 1)]);
        else UpdateSessionBar();
    }

    private void UpdateSessionBar()
    {
        SessionBar.Visibility = _active is null ? Visibility.Collapsed : Visibility.Visible;
        if (_active?.Session is { } session)
        {
            SessionAccount.Text = $"{(session.Server.Protocol == Protocol.Ssh ? "SSH" : "RDP")} as {session.Account.Name}";
            SizeText.Text = session.Size == "" ? "" : session.Size + (session.Server.Protocol == Protocol.Rdp && _display.For(session.Server) is not null ? ", fitted to the window" : ", follows the window");
            ScreenSizeButton.Visibility = session.Server.Protocol == Protocol.Rdp ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowStage();
        Tabs.Children.Clear();
        foreach (var tab in _tabs) Tabs.Children.Add(TabHeader(tab));
    }

    private Border TabHeader(Tab tab)
    {
        var active = tab == _active;
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = tab.Session.Server.Name + (tab.Session.IsConnected ? "" : tab.Session.HasEnded ? "  (not connected)" : "  (connecting…)"), FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal });
        text.Children.Add(new TextBlock { Text = tab.Customer, FontSize = 11, Foreground = (Brush)FindResource("Quiet") });
        var pick = new Button { Style = (Style)FindResource("Flat"), Content = text, Padding = new Thickness(10, 0, 4, 0) };
        pick.Click += (_, _) => Activate(tab);
        var close = new Button { Style = (Style)FindResource("Flat"), Content = "×", Padding = new Thickness(7, 0, 7, 0), MinHeight = 22, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(close, "Close " + tab.Session.Server.Name);
        close.Click += (_, _) => CloseTab(tab);
        return new Border
        {
            BorderBrush = tab.Color, BorderThickness = new Thickness(0, 3, 0, 0), Margin = new Thickness(0, 0, 3, 0),
            Background = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xD8, 0xE0, 0xE9)),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { pick, close } }
        };
    }

    private async void OnReconnect(object sender, RoutedEventArgs e)
    {
        if (_active is not { } tab) return;
        await TryAsync(async () =>
        {
            var (server, account) = (tab.Session.Server, tab.Session.Account);
            if (account.Id != "") await ConnectAsync(server, account, null, tab);
            // A typed password isn't kept, so ask again.
            else if (Dialogs.SignIn(this, server, account) is { } entered) await ConnectAsync(server, entered.Account, entered.Secret ?? new Secret(null), tab);
        });
    }

    private void OnDisconnect(object sender, RoutedEventArgs e) { if (_active is { } tab) CloseTab(tab); }

    // ---- For the automatic check -----------------------------------------------------------

    internal void SearchFor(string text) => Search.Text = text;

    /// <summary>For the pictures on the website. Leaves out what is only true in the demo, and adds nothing.</summary>
    internal async Task PrepareForPicturesAsync()
    {
        // The invented domain controller and its administrator belong in Tier 0.
        var contoso = _vault.Customers.First(c => c.Name == "Contoso");
        var tier0 = await Store.CreateTier0FolderAsync(contoso);
        var admin = await Store.SaveAccountAsync(_vault.Accounts.First(a => a.Name == "con-admin-t0") with { FolderId = tier0.Id }, null);
        await Store.SaveServerAsync(_vault.Servers.First(s => s.Name == "CON-DC01") with { FolderId = tier0.Id, DefaultAccountId = admin.Id });
        // Only kinds of accounts that have been tested.
        await Store.SaveAccountAsync(_vault.Accounts.First(a => a.Name == "admin@fabrikam.example") with { Name = "fab-admin", UserName = "fab-admin", Type = AccountType.Local }, null);
        await Store.SaveAccountAsync(_vault.Accounts.First(a => a.Name == "ops") with { Name = "nw-admin", Type = AccountType.SshPassword }, null);
        await ReloadAsync();
        ExpandAll();
        PrepareTexts();
    }

    private void PrepareTexts()
    {
        UpdateButton.Visibility = Visibility.Collapsed;
        NewBadge.Visibility = Visibility.Collapsed;
        SecuredButton.Visibility = Visibility.Collapsed;
        StatusText.Text = $"{_vault.Customers.Count} environments, {_vault.Servers.Count} servers, {_vault.Accounts.Count} accounts";
    }

    /// <summary>On the build machine, the pictures show sessions to a throwaway account there.</summary>
    internal static bool RealSessionsInDemo { get; set; }
    internal void ReconnectForTest() => OnReconnect(this, new RoutedEventArgs());
    internal void CloseActiveForTest() => OnDisconnect(this, new RoutedEventArgs());
    internal string StatusForTest => StatusText.Text;
    internal void CloseTabsForTest() { foreach (var tab in _tabs.ToList()) CloseTab(tab); }
    internal Session? ActiveSession => _active?.Session;

    internal async Task ConnectForPictureAsync(string name, string accountName, Server real, Account account, Secret secret)
    {
        var used = await Store.SaveAccountAsync(_vault.Accounts.First(a => a.Name == accountName) with { UserName = account.UserName, Domain = account.Domain, ConfirmEachUse = false }, secret);
        var server = await Store.SaveServerAsync(_vault.Servers.First(s => s.Name == name) with { Address = real.Address, HostKey = real.HostKey, DefaultAccountId = used.Id });
        await ReloadAsync();
        PrepareTexts();
        await ConnectAsync(server, used);
    }

    internal Task DemoConnectAsync(string name)
    {
        var server = _vault.Servers.First(s => s.Name == name);
        return ConnectAsync(server, Rules.DefaultAccount(server, _vault)! with { ConfirmEachUse = false });
    }
    internal Task DemoConnectAsync(string _, Server server, Account account) => ConnectAsync(server, account);
    internal bool IsUnlocked => _store is not null;
    internal VaultSnapshot Vault => _vault;
    internal void LockForTest() => _ = LockAsync();
    internal bool ShowsWork => Work.Visibility == Visibility.Visible;
    internal int ConnectedTabs => _tabs.Count(t => t.Session.IsConnected);
    internal bool TreeIsEmpty => Tree.ItemsSource is null;
}
