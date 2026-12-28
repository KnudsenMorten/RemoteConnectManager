namespace Rcm.Core;

/// <summary>A group of people in Keeper that a folder can be shared with.</summary>
public sealed record Team(string Id, string Name);

public sealed record ListedAccount(string Name, AccountType Type, string UserName, string Domain);

public sealed record ListedServer(string Name, string Address, int Port, Protocol Protocol, string Account, bool Tier0);

public sealed record EnvironmentPlan(
    string Name, bool Tier0, string? TeamId, string? Tier0TeamId,
    IReadOnlyList<ListedAccount> Accounts, IReadOnlyList<ListedServer> Servers);

public sealed record EnvironmentResult(Customer Customer, int Servers, int Accounts, int AlreadyThere, IReadOnlyList<string> NeedPassword);

/// <summary>
/// Sets up a customer: one shared folder, or Tier 1 and Tier 0, each with Servers, when the operator wants them apart.
/// Each tier is shared on its own, and works the same way: the operator decides which accounts are used where. The accounts are personal, so sharing the servers never gives them away. Running it again adds only what is missing.
/// </summary>
public static partial class Environments
{
    public const string ServersFolder = "Servers", CredentialsFolder = "Credentials", Tier0Folder = "Tier 0", Tier1Folder = "Tier 1";

    /// <summary>One account per line: name; type; user name; domain. Lists from earlier versions may end with tier0, which no longer means anything.</summary>
    public static IReadOnlyList<ListedAccount> ReadAccounts(string text) => Read(text, "Accounts", 5, cells =>
    {
        var type = cells[1].ToUpperInvariant().Replace(" ", "") switch
        {
            "AD" => AccountType.ActiveDirectory,
            "ENTRA" or "ENTRAID" => AccountType.EntraId,
            "LOCAL" => AccountType.Local,
            "SSHKEY" => AccountType.SshKey,
            "SSH" or "SSHPASSWORD" => AccountType.SshPassword,
            _ => throw new RuleException("the type must be AD, Entra, Local, SSH key or SSH password"),
        };
        _ = IsTier0(cells[4]);
        var account = new ListedAccount(cells[0], type, cells[2], cells[3]);
        Rules.Validate(new Account { CustomerId = "", Name = account.Name, Type = type, UserName = account.UserName });
        return account;
    });

    /// <summary>One server per line: name; address; RDP or SSH; default account; tier0.</summary>
    public static IReadOnlyList<ListedServer> ReadServers(string text) => Read(text, "Servers", 5, ReadServer);

    internal static ListedServer ReadServer(string[] cells)
    {
        var protocol = cells[2].ToUpperInvariant() switch
        {
            "" or "RDP" => Protocol.Rdp,
            "SSH" => Protocol.Ssh,
            _ => throw new RuleException("the protocol must be RDP or SSH"),
        };
        var (address, port) = (cells[1], 0);
        var colon = address.LastIndexOf(':');
        if (colon > 0 && address.IndexOf(':') == colon)
        {
            if (!int.TryParse(address[(colon + 1)..], out port) || port == 0) throw new RuleException("the port must be a number");
            address = address[..colon];
        }
        var server = new ListedServer(cells[0], address, port, protocol, cells[3], IsTier0(cells[4]));
        Rules.Validate(new Server { CustomerId = "", Name = server.Name, Address = address, Port = port });
        return server;
    }

    /// <summary>Checks the whole plan before anything is created.</summary>
    public static void Validate(EnvironmentPlan plan, Customer? existing, VaultSnapshot vault)
    {
        if (string.IsNullOrWhiteSpace(plan.Name)) throw new RuleException("Enter a name.");
        if (existing is null && vault.Customers.Any(c => Same(c.Name, plan.Name)))
            throw new RuleException($"{plan.Name} already exists. Right-click it and choose \"Add from a list\".");
        if (!plan.Tier0 && plan.Servers.Any(s => s.Tier0))
            throw new RuleException("The list has tier 0 servers. Turn on the Tier 0 folder.");

        foreach (var tier in vault.Folders.Where(f => f.CustomerId == existing?.Id && f.IsTier && (f.IsTier0 ? plan.Tier0TeamId : plan.TeamId) is not null)) OwnLogins.CheckAccess(tier, vault);

        if (existing is not null && vault.Folders.Any(f => f.IsTier0 && f.Id == existing.Id))
            throw new RuleException($"RCM only finds Tier 0 of {existing.Name}. If you also have its Tier 1 folder, put the two in one folder in Keeper.");

        var known = vault.Accounts.Where(a => a.CustomerId == existing?.Id && !a.IsDelegated)
            .Select(a => new ListedAccount(a.Name, a.Type, a.UserName, a.Domain))
            .Concat(plan.Accounts).ToList();
        foreach (var server in plan.Servers.Where(s => s.Account != ""))
        {
            var account = known.FirstOrDefault(a => Same(a.Name, server.Account))
                ?? throw new RuleException($"{server.Name}: there is no account called {server.Account}.");
            if (!Rules.Fits(account.Type, server.Protocol))
                throw new RuleException($"{server.Name}: {account.Name} can't be used for {(server.Protocol == Protocol.Ssh ? "SSH" : "RDP")}.");
        }
    }

    public static async Task<EnvironmentResult> CreateAsync(IVaultStore store, EnvironmentPlan plan, Customer? existing, IProgress<string>? progress = null)
    {
        var vault = await store.LoadAsync();
        Validate(plan, existing, vault);

        progress?.Report("Creating folders…");
        var customer = existing ?? await store.CreateCustomerAsync(plan.Name.Trim());
        var folders = vault.Folders.Where(f => f.CustomerId == customer.Id).ToList();
        async Task<Folder> FolderAsync(string? parentId, string name) =>
            folders.FirstOrDefault(f => !f.IsTier0 && f.ParentId == parentId && Same(f.Name, name)) ?? await store.CreateFolderAsync(customer.Id, parentId, name);
        // Without a Tier 0 there is nothing to keep apart, so the servers lie directly in the environment.
        var tiers = plan.Tier0 || folders.Any(f => f.IsTier0);
        async Task<string> TierAsync(Folder tier) => tiers || folders.Any(f => f.ParentId == tier.Id && Same(f.Name, ServersFolder)) ? (await FolderAsync(tier.Id, ServersFolder)).Id : tier.Id;
        var tier1 = existing is null ? new Folder(customer.Id, customer.Id, null, Tier1Folder) : folders.FirstOrDefault(f => f.Id == customer.Id) ?? await FolderAsync(null, Tier1Folder);
        var tier1Servers = await TierAsync(tier1);
        var tier0 = folders.FirstOrDefault(f => f.IsTier0);
        if (plan.Tier0) tier0 ??= await store.CreateTier0FolderAsync(customer);
        var tier0Servers = tier0 is null ? null : await TierAsync(tier0);

        var accounts = vault.Accounts.Where(a => a.CustomerId == customer.Id && !a.IsDelegated).ToList();
        var names = vault.Servers.Where(s => s.CustomerId == customer.Id).Select(s => s.Name.ToUpperInvariant()).ToHashSet();
        var needPassword = new List<string>();
        int addedServers = 0, addedAccounts = 0, there = 0;
        foreach (var a in plan.Accounts)
        {
            if (accounts.Any(x => Same(x.Name, a.Name))) { there++; continue; }
            progress?.Report($"Adding {a.Name}…");
            accounts.Add(await store.SaveAccountAsync(new Account
            {
                CustomerId = customer.Id, Name = a.Name, Type = a.Type, IsOwn = true,
                UserName = a.UserName, Domain = a.Domain,
            }, null));
            addedAccounts++;
            if (a.Type != AccountType.EntraId) needPassword.Add(a.Name);
        }
        foreach (var s in plan.Servers)
        {
            if (!names.Add(s.Name.ToUpperInvariant())) { there++; continue; }
            progress?.Report($"Adding {s.Name}…");
            await store.SaveServerAsync(new Server
            {
                CustomerId = customer.Id, FolderId = s.Tier0 ? tier0Servers : tier1Servers, Name = s.Name, Address = s.Address,
                Port = s.Port, Protocol = s.Protocol, DefaultAccountId = accounts.FirstOrDefault(a => Same(a.Name, s.Account))?.Id,
            });
            addedServers++;
        }

        // Shared last, so nobody sees a half-finished customer.
        var sharing = new List<Func<Task>>();
        AddSharing(store, plan, customer, tier0, sharing);
        if (sharing.Count > 0) progress?.Report("Giving access…");
        foreach (var share in sharing) await share();
        return new(customer, addedServers, addedAccounts, there, needPassword);
    }

    /// <summary>Pro gives teams access. Community has no such part, so nothing is shared.</summary>
    static partial void AddSharing(IVaultStore store, EnvironmentPlan plan, Customer customer, Folder? tier0, List<Func<Task>> steps);

    /// <summary>True for the Tier 0 folder and every folder below it.</summary>
    public static bool IsInTier0(string? folderId, IReadOnlyList<Folder> folders)
    {
        var seen = new HashSet<string>();
        while (folderId is not null && seen.Add(folderId) && folders.FirstOrDefault(f => f.Id == folderId) is { } folder)
        {
            if (folder.IsTier0) return true;
            folderId = folder.ParentId;
        }
        return false;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool IsTier0(string cell) => cell.ToUpperInvariant().Replace(" ", "") switch
    {
        "" => false,
        "TIER0" or "T0" => true,
        _ => throw new RuleException("the last column must be tier0 or empty"),
    };

    private static List<T> Read<T>(string text, string list, int columns, Func<string[], T> read)
    {
        var found = new List<T>();
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.Trim('\r', ' ');
            if (line.Trim() == "" || line.StartsWith('#')) continue;
            var cells = line.Split(line.Contains(';') ? ';' : line.Contains('\t') ? '\t' : ',').Select(c => c.Trim()).ToArray();
            try
            {
                if (cells.Length > columns) throw new RuleException("there are too many columns. Never put passwords in the list");
                found.Add(read([.. cells, .. Enumerable.Repeat("", columns - cells.Length)]));
            }
            catch (RuleException e) { throw new RuleException($"{list}, line {number}: {e.Message.TrimEnd('.')}."); }
        }
        return found;
    }
}
