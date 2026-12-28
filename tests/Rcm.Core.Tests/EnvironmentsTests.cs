using Rcm.Core;
using Xunit;

public partial class EnvironmentsTests
{
    private const string AccountList = "# comment\nadm-t1; AD; adm-t1; contoso.example\r\nadm-t0; AD; adm-t0; contoso.example; tier0\n\nweb; Entra; admin@contoso.example";
    private const string ServerList = "SQL1; sql1.contoso.example; RDP; adm-t1\nDC1; dc1.contoso.example:3390; ; adm-t0; tier0\nWEB1, web1, RDP, web";

    private static EnvironmentPlan Plan(string accounts = AccountList, string servers = ServerList, bool tier0 = true, string name = "Contoso") =>
        new(name, tier0, "t1", "t2", Environments.ReadAccounts(accounts), Environments.ReadServers(servers));

    [Fact]
    public async Task Tier_0_is_kept_and_shared_apart()
    {
        var store = new MemoryStore();
        var result = await Environments.CreateAsync(store, Plan(), null);
        var vault = await store.LoadAsync();
        var tier0 = vault.Folders.Single(f => f.IsTier0);

        Assert.Equal(new[] { "DC1" }, vault.Servers.Where(s => Environments.IsInTier0(s.FolderId, vault.Folders)).Select(s => s.Name));
        var account = vault.Accounts.Single(a => a.Name == "adm-t0");
        string Path(string? id) => vault.Folders.FirstOrDefault(f => f.Id == id) is { } f ? Path(f.ParentId) + "/" + f.Name : "";
        Assert.Equal("/Tier 0/Servers", Path(vault.Servers.Single(s => s.Name == "DC1").FolderId));
        Assert.Equal("/Tier 1/Servers", Path(vault.Servers.Single(s => s.Name == "SQL1").FolderId));
        // The folders are shared, so no account may lie in them.
        Assert.All(vault.Accounts, a => Assert.True(a is { IsOwn: true, FolderId: null }));
        Assert.All(vault.Accounts, a => Assert.False(a.ConfirmEachUse));   // the operator turns it on
        Assert.Equal(account.Id, vault.Servers.Single(s => s.Name == "DC1").DefaultAccountId);
        Assert.Equal(3390, vault.Servers.Single(s => s.Name == "DC1").Port);
        Assert.Equal(new[] { "adm-t1", "adm-t0" }, result.NeedPassword);
    }

    [Fact]
    public async Task Running_again_adds_nothing_twice()
    {
        var store = new MemoryStore();
        var customer = (await Environments.CreateAsync(store, Plan(), null)).Customer;
        var again = await Environments.CreateAsync(store, Plan(), customer);
        Assert.Equal((0, 0, 6), (again.Servers, again.Accounts, again.AlreadyThere));
        Assert.Equal(4, (await store.LoadAsync()).Folders.Count);
        // The operator decides which account is used where, also across the tiers.
        Assert.Equal(1, (await Environments.CreateAsync(store, Plan("", "S2; s2; RDP; adm-t0"), customer)).Servers);
    }

    [Theory]
    [InlineData("a; AD; a; contoso.example; ; P@ssw0rd", "")]     // a password column
    [InlineData("a; Telnet; a", "")]
    [InlineData("a; Entra; no-domain", "")]
    [InlineData("", "S1; s1; Telnet")]
    [InlineData("", "S1; s1:abc")]
    [InlineData("", "S1; s1; RDP; unknown")]
    [InlineData("k; SSH key; k", "S1; s1; RDP; k")]
    public async Task Mistakes_stop_before_anything_is_created(string accounts, string servers)
    {
        var store = new MemoryStore();
        await Assert.ThrowsAsync<RuleException>(async () => await Environments.CreateAsync(store, Plan(accounts, servers), null));
        Assert.Empty((await store.LoadAsync()).Customers);
    }

    [Fact]
    public async Task Tier_0_lines_need_the_tier_0_folder() =>
        await Assert.ThrowsAsync<RuleException>(() => Environments.CreateAsync(new MemoryStore(), Plan(tier0: false), null));

    [Fact]
    public async Task An_existing_name_is_refused()
    {
        var store = new MemoryStore();
        await store.CreateCustomerAsync("contoso");
        await Assert.ThrowsAsync<RuleException>(() => Environments.CreateAsync(store, Plan(), null));
    }
}
