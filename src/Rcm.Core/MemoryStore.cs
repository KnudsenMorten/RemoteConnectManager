namespace Rcm.Core;

/// <summary>Keeps everything in memory. Used for demo mode and tests.</summary>
public sealed partial class MemoryStore : IVaultStore
{
    private readonly Dictionary<string, Customer> _customers = [];
    private readonly Dictionary<string, Folder> _folders = [];
    private readonly Dictionary<string, Server> _servers = [];
    private readonly Dictionary<string, Account> _accounts = [];
    private readonly Dictionary<string, Secret> _secrets = [];
    private int _next;

    public string SignedInAs => "demo@example.com";
    public IReadOnlyList<string> PassedSteps => ["Code from your authenticator app", "Windows Hello passkey"];
    public string DataCentre => "";
    public Task<bool> IsReachableAsync() => Task.FromResult(true);

    public bool IsMasterPassword(string password) => password == "demo";
    public bool AllowsOffline { get; set; } = true;
    public double? PasswordChanged { get; set; } = 1;

    public Task<VaultSnapshot> LoadAsync(bool full = false) => Task.FromResult(new VaultSnapshot(
        [.. _customers.Values], [.. _folders.Values], [.. _servers.Values], [.. _accounts.Values]));

    public Task<Secret> GetSecretAsync(string accountId) =>
        Task.FromResult(_secrets.GetValueOrDefault(accountId) ?? new Secret(null));

    public Task<Customer> CreateCustomerAsync(string name)
    {
        var customer = new Customer(NewId(), name);
        _folders[customer.Id] = new Folder(customer.Id, customer.Id, null, Environments.Tier1Folder);
        return Task.FromResult(_customers[customer.Id] = customer);
    }

    public Task ArrangeAsync(Customer customer) => Task.CompletedTask;

    public Task<Folder> CreateFolderAsync(string customerId, string? parentId, string name)
    {
        var folder = new Folder(NewId(), customerId, parentId ?? customerId, name);
        return Task.FromResult(_folders[folder.Id] = folder);
    }

    public Task<Folder> CreateTier0FolderAsync(Customer customer)
    {
        var folder = new Folder(NewId(), customer.Id, null, Environments.Tier0Folder, true);
        return Task.FromResult(_folders[folder.Id] = folder);
    }

    public Task KeepForMyselfAsync(Account account) { _accounts[account.Id] = account with { IsOwn = true, FolderId = null }; return Task.CompletedTask; }

    public Task RenameFolderAsync(Folder folder, string name) { _folders[folder.Id] = _folders[folder.Id] with { Name = name }; return Task.CompletedTask; }
    public Task MoveFolderAsync(Folder folder, string? parentId) { _folders[folder.Id] = _folders[folder.Id] with { ParentId = parentId }; return Task.CompletedTask; }
    public Task SetFolderDefaultAsync(Folder folder, string? accountId) { _folders[folder.Id] = _folders[folder.Id] with { DefaultAccountId = accountId }; return Task.CompletedTask; }
    public Task MoveServerAsync(Server server, string? folderId) { _servers[server.Id] = _servers[server.Id] with { FolderId = folderId }; return Task.CompletedTask; }

    public async Task<int> AddServersAsync(IReadOnlyList<Server> servers)
    {
        foreach (var server in servers) await SaveServerAsync(server);
        return servers.Count;
    }

    public Task<Server> SaveServerAsync(Server server)
    {
        if (server.Id == "") server = server with { Id = NewId(), FolderId = server.FolderId ?? server.CustomerId };
        return Task.FromResult(_servers[server.Id] = server);
    }

    public Task<Account> SaveAccountAsync(Account account, Secret? secret)
    {
        if (account.Id == "") account = account with { Id = NewId(), FolderId = account.IsOwn ? null : account.FolderId ?? account.CustomerId };
        if (secret is not null) _secrets[account.Id] = secret;
        return Task.FromResult(_accounts[account.Id] = account);
    }

    public Task DeleteServerAsync(string serverId) { _servers.Remove(serverId); return Task.CompletedTask; }

    public Task DeleteAccountAsync(string accountId)
    {
        _accounts.Remove(accountId);
        _secrets.Remove(accountId);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() { _secrets.Clear(); return ValueTask.CompletedTask; }

    private string NewId() => "m" + ++_next;

    public static async Task<MemoryStore> CreateDemoAsync()
    {
        var store = new MemoryStore();
        async Task<Account> Account(Customer c, string name, AccountType type, string user, string domain = "", bool confirm = false) =>
            await store.SaveAccountAsync(new Account { CustomerId = c.Id, Name = name, Type = type, UserName = user, Domain = domain, ConfirmEachUse = confirm }, new Secret("demo"));
        async Task Server(Customer c, string name, string address, Account account, Folder? folder = null, Protocol protocol = Protocol.Rdp) =>
            await store.SaveServerAsync(new Server { CustomerId = c.Id, FolderId = folder?.Id, Name = name, Address = address, Protocol = protocol, DefaultAccountId = account.Id });

        var contoso = await store.CreateCustomerAsync("Contoso");
        var europe = await store.CreateFolderAsync(contoso.Id, null, "West Europe");
        var tier0 = await Account(contoso, "con-admin-t0", AccountType.ActiveDirectory, "con-admin-t0", "CONTOSO", true);
        var tier1 = await Account(contoso, "con-admin", AccountType.ActiveDirectory, "con-admin", "CONTOSO");
        await Account(contoso, "con-local", AccountType.Local, "con-local");
        var network = await Account(contoso, "con-ssh", AccountType.SshPassword, "con-ssh");
        await Server(contoso, "CON-DC01", "con-dc01.contoso.example", tier0, europe);
        await Server(contoso, "CON-APP01", "con-app01.contoso.example", tier1, europe);
        await Server(contoso, "CON-SQL01", "con-sql01.contoso.example", tier1, europe);
        await Server(contoso, "CON-WEB01", "con-web01.contoso.example", network, null, Protocol.Ssh);

        var fabrikam = await store.CreateCustomerAsync("Fabrikam");
        var entra = await Account(fabrikam, "admin@fabrikam.example", AccountType.EntraId, "admin@fabrikam.example");
        await Server(fabrikam, "FAB-APP01", "fab-app01.fabrikam.example", entra);

        var northwind = await store.CreateCustomerAsync("Northwind");
        var key = await Account(northwind, "ops", AccountType.SshKey, "ops");
        await Server(northwind, "NW-WEB01", "nw-web01.northwind.example", key, null, Protocol.Ssh);
        return store;
    }
}
