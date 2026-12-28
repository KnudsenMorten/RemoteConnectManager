using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Rcm.Core;

namespace Rcm.App;

using Folder = Rcm.Core.Folder;

internal static partial class Dialogs
{
    private static readonly (AccountType, string)[] AccountTypes =
    [
        (AccountType.ActiveDirectory, "AD: user, password and domain"),
        (AccountType.EntraId, "Entra ID web sign-in (no password stored)"),
        (AccountType.Local, "Local account on the server"),
        (AccountType.SshKey, "SSH key"),
        (AccountType.SshPassword, "SSH password"),
    ];

    public static string? AskName(Window owner, string title, string label, string value = "", string save = "Create")
    {
        TextBox? name = null;
        var form = new FormDialog(owner, title, save, () => { if (string.IsNullOrWhiteSpace(name!.Text)) throw new RuleException("Enter a name."); });
        name = form.Text(label, value);
        return form.ShowDialog() == true ? name.Text.Trim() : null;
    }

    /// <summary>For when Windows Hello isn't set up or was cancelled. Returns true only for the right password.</summary>
    public static bool ConfirmMasterPassword(Window? owner, string what, Func<string, bool> isRight) => MasterPasswordForm(owner, what, isRight).ShowDialog() == true;

    internal static FormDialog MasterPasswordForm(Window? owner, string what, Func<string, bool> isRight)
    {
        PasswordBox? password = null;
        var form = new FormDialog(owner, "Use master password instead", "Confirm", () =>
        {
            var entered = password!.Password;
            password.Clear();
            if (entered == "" || !isRight(entered)) throw new RuleException("That isn't your Keeper master password.");
        });
        form.Note("Windows Hello didn't confirm. Your Keeper master password works too. It isn't saved.");
        password = form.Password(what);
        form.Loaded += (_, _) => password.Focus();
        return form;
    }

    /// <summary>The default account of a folder, and whether servers in it give up their own.</summary>
    public static (string? AccountId, bool Replace)? FolderDefault(Window? owner, Folder folder, VaultSnapshot vault) =>
        FolderDefaultForm(owner, folder, vault, out var read).ShowDialog() == true ? read() : null;

    internal static FormDialog FolderDefaultForm(Window? owner, Folder folder, VaultSnapshot vault, out Func<(string?, bool)> result)
    {
        var form = new FormDialog(owner, "Default account for " + folder.Name, "Save", () => { });
        var choices = new List<(string?, string)> { (null, "None") };
        choices.AddRange(Folders.AccountsFor(folder, vault).Select(a => ((string?)a.Id, a.Name)));
        var account = form.Choice("Default account", choices, folder.DefaultAccountId, "Used by servers in this folder and the folders in it.");
        var replace = form.Check("Also use it for servers that have their own default account", false);
        form.Note("Without this, those servers keep their own.");
        result = () => (FormDialog.Chosen<string?>(account), replace.IsChecked == true);
        return form;
    }

    public static Server? Edit(Window? owner, Server server, VaultSnapshot vault) => ServerForm(owner, server, vault, out var read).ShowDialog() == true ? read() : null;

    internal static FormDialog ServerForm(Window? owner, Server server, VaultSnapshot vault, out Func<Server> result)
    {
        Func<Server>? read = null;
        var form = new FormDialog(owner, server.Id == "" ? "New server" : "Server properties", "Save", () => Rules.Validate(read!()));
        var name = form.Text("Name", server.Name);
        var protocol = form.Choice("Protocol", [(Protocol.Rdp, "RDP"), (Protocol.Ssh, "SSH")], server.Protocol);
        var address = form.Text("Address", server.Address, "Entra web sign-in needs the server's name; an IP address doesn't work.");
        var port = form.Text("Port", server.Port > 0 ? server.Port.ToString() : "", "Leave empty for the normal port.");
        var choices = new List<(string?, string)> { (null, Folders.InheritedAccount(server, vault) is { } inherited ? $"The folder's: {inherited.Name}" : "The folder's, or ask each time") };
        choices.AddRange(vault.Accounts.Where(a => a.CustomerId == server.CustomerId).OrderBy(a => a.Name).Select(a => ((string?)a.Id, a.Name)));
        var account = form.Choice("Default account", choices, server.DefaultAccountId, "People who don't have this account use their own login instead.");
        var clipboard = form.Check("Allow copy and paste (text and files)", server.AllowClipboard);
        var drives = form.Check("Make this PC's drives available on the server", server.AllowDrives);
        form.Note("Both are off by default, so a compromised server can't read your clipboard or files.");
        var restricted = form.Check("Restricted Admin: don't send the password to the server", server.RestrictedAdmin);
        form.Note("The server must allow it, and the account must be an administrator there.");
        var forget = form.Check("Forget the saved SSH host key", false);
        void Update()
        {
            var rdp = FormDialog.Chosen<Protocol>(protocol) == Protocol.Rdp;
            clipboard.IsEnabled = drives.IsEnabled = restricted.IsEnabled = rdp;
            forget.Visibility = !rdp && server.HostKey is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        protocol.SelectionChanged += (_, _) => Update();
        Update();
        read = () => server with
        {
            Name = name.Text.Trim(), Protocol = FormDialog.Chosen<Protocol>(protocol), Address = address.Text.Trim(),
            Port = port.Text.Trim() == "" ? 0 : int.TryParse(port.Text, out var number) && number > 0 ? number : -1,
            DefaultAccountId = FormDialog.Chosen<string?>(account),
            AllowClipboard = clipboard.IsChecked == true, AllowDrives = drives.IsChecked == true, RestrictedAdmin = restricted.IsChecked == true,
            HostKey = forget.IsChecked == true || address.Text.Trim() != server.Address ? null : server.HostKey,
        };
        result = read;
        return form;
    }

    public static (Account Account, Secret? Secret)? Edit(Window? owner, Account account) =>
        AccountForm(owner, account, out var read).ShowDialog() == true ? read() : null;

    /// <summary>Asks for user name and password for one connection. IsOwn in the answer means that the user wants to keep it.</summary>
    public static (Account Account, Secret? Secret)? SignIn(Window? owner, Server server, Account account) =>
        SignInForm(owner, server, account, out var read).ShowDialog() == true ? read() : null;

    internal static FormDialog SignInForm(Window? owner, Server server, Account account, out Func<(Account, Secret?)> result)
    {
        Func<(Account Account, Secret? Secret)>? read = null;
        var form = new FormDialog(owner, "Sign in to " + server.Name, "Connect", () =>
        {
            var (entered, secret) = read!();
            Rules.Validate(entered);
            if (entered.Type != AccountType.EntraId && secret is null) throw new RuleException("Enter the password or key.");
        });
        if (account.Id != "") form.Note($"{account.Name} has no password in Keeper yet.");
        var user = form.Text("User name", account.UserName);
        var password = form.Password("Password", account.Id == "" ? null : "Used for this connection only, and not saved.");
        var domain = form.Text("Domain", account.Domain, "Not needed when the user name is written as user@domain.");
        var key = form.Text("Private key", "", "Paste an OpenSSH or PEM key. Enter its passphrase, if any, as the password.", multiline: true);
        var type = form.Choice("Type", AccountTypes.Where(t => Rules.Fits(t.Item1, server.Protocol)).ToArray(), account.Type);
        type.IsEnabled = account.Id == "";
        var keep = form.Check("Remember this login for my servers in this environment", account.IsOwn);
        if (account.Id != "") keep.Visibility = Visibility.Collapsed;
        else form.Note("It is saved in your own Keeper vault when the server accepts it. Nobody else sees it. Without this, it is used once.");
        void Update()
        {
            var chosen = FormDialog.Chosen<AccountType>(type);
            FormDialog.SetVisible(domain, chosen == AccountType.ActiveDirectory);
            FormDialog.SetVisible(password, chosen != AccountType.EntraId);
            FormDialog.SetVisible(key, chosen == AccountType.SshKey);
        }
        type.SelectionChanged += (_, _) => Update();
        Update();
        read = () =>
        {
            var chosen = FormDialog.Chosen<AccountType>(type);
            var entered = new Secret(chosen == AccountType.EntraId ? null : password.Password, chosen == AccountType.SshKey ? key.Text : null);
            return (account with
            {
                Name = user.Text.Trim(), Type = chosen, UserName = user.Text.Trim(), Domain = chosen == AccountType.ActiveDirectory ? domain.Text.Trim() : "", ConfirmEachUse = false,
                IsOwn = account.Id == "" ? keep.IsChecked == true : account.IsOwn, IsMyDefault = account.Id == "" ? keep.IsChecked == true : account.IsMyDefault,
            }, entered.IsEmpty ? null : entered);
        };
        result = read;
        return form;
    }

    internal static FormDialog AccountForm(Window? owner, Account account, out Func<(Account, Secret?)> result)
    {
        Func<(Account Account, Secret? Secret)>? read = null;
        var isNew = account.Id == "";
        var form = new FormDialog(owner, isNew ? "New account" : "Account", "Save", () =>
        {
            Rules.Validate(read!().Account);
        });
        var name = form.Text("Name in RCM", account.Name);
        var type = form.Choice("Type", AccountTypes, account.Type);
        var user = form.Text("User name", account.UserName);
        var domain = form.Text("Domain", account.Domain, "Not needed when the user name is written as user@domain.");
        var password = form.Password("Password", isNew ? "RCM can use it or replace it, but never shows it." : "Leave empty to keep the current one. RCM never shows it.");
        var key = form.Text("Private key", "", "Paste an OpenSSH or PEM key. Enter its passphrase, if any, as the password.", multiline: true);
        var confirm = form.Check("Ask for Windows Hello when this account is used (recommended for tier 0)", account.ConfirmEachUse);
        type.IsEnabled = isNew;
        form.Note(!account.IsOwn ? "This account lies in the environment's folder, so everybody with access gets it. Right-click it to make it personal."
            : account.IsShared ? "Your account, shared with the people you chose. They can also read its password in Keeper."
            : "Personal: only you can see and use it." + (Edition.IsPro ? " To share it with somebody, right-click it afterwards and choose Share." : ""));
        var mine = form.Check("Use it by default on my servers in this environment", account.IsMyDefault);
        mine.Visibility = account.IsOwn ? Visibility.Visible : Visibility.Collapsed;
        void Update()
        {
            var chosen = FormDialog.Chosen<AccountType>(type);
            FormDialog.SetVisible(domain, chosen == AccountType.ActiveDirectory);
            FormDialog.SetVisible(password, chosen != AccountType.EntraId);
            FormDialog.SetVisible(key, chosen == AccountType.SshKey);
        }
        type.SelectionChanged += (_, _) => Update();
        Update();
        read = () =>
        {
            var chosen = FormDialog.Chosen<AccountType>(type);
            var entered = new Secret(chosen == AccountType.EntraId ? null : password.Password, chosen == AccountType.SshKey ? key.Text : null);
            return (account with
            {
                Name = name.Text.Trim(), Type = chosen, UserName = user.Text.Trim(),
                Domain = chosen == AccountType.ActiveDirectory ? domain.Text.Trim() : "", ConfirmEachUse = confirm.IsChecked == true,
                IsMyDefault = account.IsOwn && mine.IsChecked == true,
            }, entered.IsEmpty ? null : entered);
        };
        result = read;
        return form;
    }

    /// <summary>One login for the chosen environments, so a new user can start with the email and password they already have.</summary>
    internal static (IReadOnlyList<Account> Logins, Secret? Secret)? OwnLogin(Window? owner, string email, VaultSnapshot vault, string? customerId) =>
        OwnLoginForm(owner, email, vault, customerId, out var read).ShowDialog() == true ? read() : null;

    internal static FormDialog OwnLoginForm(Window? owner, string email, VaultSnapshot vault, string? customerId, out Func<(IReadOnlyList<Account> Logins, Secret? Secret)> result)
    {
        Func<(IReadOnlyList<Account> Logins, Secret? Secret)>? read = null;
        var form = new FormDialog(owner, "My login for servers", "Save", () =>
        {
            var (logins, secret) = read!();
            if (logins.Count == 0) throw new RuleException("Choose at least one environment.");
            Rules.Validate(logins[0]);
            if (logins[0].Type != AccountType.EntraId && secret is null) throw new RuleException("Enter the password.");
        });
        form.Note("RCM uses this login by default on your Windows servers. It is saved in your own Keeper vault, and nobody else sees it.");
        var user = form.Text("User name", email, "The email you use for Keeper is filled in. Change it if your servers use another one.");
        var password = form.Password("Password", "The password you use on the servers, not your Keeper master password.");
        var type = form.Choice("Type", AccountTypes.Where(t => t.Item1 is AccountType.ActiveDirectory or AccountType.EntraId).ToArray(), AccountType.ActiveDirectory);
        type.SelectionChanged += (_, _) => FormDialog.SetVisible(password, FormDialog.Chosen<AccountType>(type) != AccountType.EntraId);
        form.Note("Use it in:");
        var boxes = vault.Customers.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => (Box: new CheckBox { Content = c.Name, IsChecked = c.Id == customerId || vault.Customers.Count == 1, Margin = new Thickness(0, 6, 0, 0) }, Customer: c)).ToList();
        var list = new StackPanel();
        foreach (var (box, _) in boxes) list.Children.Add(box);
        form.Insert(new ScrollViewer { Content = list, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        form.Note("Choose only environments where this login belongs. RCM sends the password to the servers there when you connect.");
        read = () =>
        {
            var chosen = FormDialog.Chosen<AccountType>(type);
            return ([.. boxes.Where(b => b.Box.IsChecked == true).Select(b => new Account
            {
                CustomerId = b.Customer.Id, Name = user.Text.Trim(), UserName = user.Text.Trim(), Type = chosen, IsOwn = true, IsMyDefault = true,
            })], chosen == AccountType.EntraId || password.Password == "" ? null : new Secret(password.Password));
        };
        result = read;
        return form;
    }

    public static EnvironmentPlan? SetUpEnvironment(Window? owner, Customer? existing, VaultSnapshot vault, IReadOnlyList<Team>? teams, string note) =>
        EnvironmentForm(owner, existing, vault, teams, note, out var read).ShowDialog() == true ? read() : null;

    /// <param name="teams">Null when this edition can't give a team access.</param>
    internal static FormDialog EnvironmentForm(Window? owner, Customer? existing, VaultSnapshot vault, IReadOnlyList<Team>? teams, string note, out Func<EnvironmentPlan> result)
    {
        Func<EnvironmentPlan>? read = null;
        var form = new FormDialog(owner, existing is null ? "New environment" : "Add to " + existing.Name, existing is null ? "Create" : "Add", () => Environments.Validate(read!(), existing, vault));
        var name = existing is null ? form.Text("Name", "") : null;
        var choices = new List<(string?, string)> { (null, existing is null ? "Only me" : "Don't change") };
        choices.AddRange((teams ?? []).Select(t => ((string?)t.Id, t.Name)));
        var team = teams is null ? null : form.Choice("Team with access", choices, null, "Read only. Members see the servers, but not your accounts.");
        if (note != "") form.Note(note);
        else if (teams is { Count: 0 }) form.Note("There are no teams in Keeper yet. Create them in Keeper's Admin Console.");
        var hasTier0 = vault.Folders.Any(f => f.CustomerId == existing?.Id && f.IsTier0);
        var tier0 = form.Check("Split it in Tier 0 and Tier 1, each with its own access", hasTier0);
        tier0.IsEnabled = !hasTier0;
        var tier0Team = teams is null ? null : form.Choice("Team with access to Tier 0", choices, null);
        var accounts = form.Text("Accounts", "", "One per line: name; AD, Entra, Local, SSH key or SSH password; user name; domain. Never passwords.", multiline: true);
        var servers = form.Text("Servers", "", "One per line: name; address; RDP or SSH; default account; tier0. Both lists can be empty.", multiline: true);
        void Update() { if (tier0Team is not null) FormDialog.SetVisible(tier0Team, tier0.IsChecked == true); }
        tier0.Click += (_, _) => Update();
        Update();
        read = () => new EnvironmentPlan(existing?.Name ?? name!.Text.Trim(), tier0.IsChecked == true, team is null ? null : FormDialog.Chosen<string?>(team),
            tier0Team is null ? null : FormDialog.Chosen<string?>(tier0Team), Environments.ReadAccounts(accounts.Text), Environments.ReadServers(servers.Text));
        result = read;
        return form;
    }

    /// <param name="Chosen">What to import.</param>
    /// <param name="All">Everything in the export, divided the way the user chose, to count what is in RCM afterwards.</param>
    internal sealed record ImportChoice(IReadOnlyList<RocketCustomer> Chosen, IReadOnlyList<RocketCustomer> All);

    internal static ImportChoice? ChooseImport(Window? owner, RocketFile file, VaultSnapshot vault, bool csv = false) =>
        ImportForm(owner, file, vault, out var read, csv).ShowDialog() == true ? read() : null;

    internal static FormDialog ImportForm(Window? owner, RocketFile file, VaultSnapshot vault, out Func<ImportChoice> result, bool csv = false)
    {
        var rows = new List<(CheckBox Box, CheckBox? Split, RocketCustomer Customer)>();
        ImportChoice Read()
        {
            IEnumerable<RocketCustomer> Parts(CheckBox? split, RocketCustomer customer) => split?.IsChecked == true ? RocketImport.Split(customer) : [customer];
            return new(RocketImport.Join(rows.Where(r => r.Box.IsChecked == true).SelectMany(r => Parts(r.Split, r.Customer))), RocketImport.Join(rows.SelectMany(r => Parts(r.Split, r.Customer))));
        }
        var form = new FormDialog(owner, csv ? "Import from CSV" : "Import from Rocket", "Import", () => { if (Read().Chosen.Count == 0) throw new RuleException("Choose at least one environment."); });
        form.Note(RocketImport.Report(file.Customers, file.Skipped, vault, csv ? "the file" : "Rocket"));
        form.Note("Everything that isn't in RCM yet is selected. Nothing is added twice." + (csv ? "" : " Rocket's passwords can't be read, so enter them in RCM afterwards."));
        var list = new StackPanel();
        foreach (var state in RocketImport.Compare(file.Customers, vault))
        {
            var customer = state.Customer;
            var status = state.IsNew ? "not in RCM"
                : state.IsComplete ? state.RenamedTo is { } other ? $"in RCM as {other}" : "in RCM"
                : $"{state.Servers.Count} servers and {state.Accounts.Count} accounts not in RCM" + (state.RenamedTo is { } name ? $", the rest is in {name}" : "");
            var box = new CheckBox { Content = new TextBlock { Text = $"{customer.Name}   {customer.Servers.Count} servers, {customer.Accounts.Count} accounts: {status}", TextWrapping = TextWrapping.Wrap }, IsChecked = state.IsNew, Margin = new Thickness(0, 6, 0, 0) };
            list.Children.Add(box);
            CheckBox? split = null;
            var folders = customer.Servers.Where(s => s.Path.Count > 0).Select(s => s.Path[0].Trim().ToUpperInvariant()).Distinct().Count();
            if (state.IsNew && folders > 1 && !csv)
                list.Children.Add(split = new CheckBox { Content = $"Make each of its {folders} folders an environment of its own", Margin = new Thickness(24, 4, 0, 0) });
            rows.Add((box, split, customer));
        }
        form.Insert(new ScrollViewer { Content = list, MaxHeight = 420, Margin = new Thickness(0, 10, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        result = Read;
        return form;
    }
}
