using Rcm.Core;
using Xunit;

public class FoldersTests
{
    private readonly MemoryStore _store = new();
    private VaultSnapshot _vault = VaultSnapshot.Empty;

    private async Task SetUpAsync()
    {
        var accounts = Environments.ReadAccounts("adm-t1; AD; adm-t1\nadm-t0; AD; adm-t0; ; tier0\nroot; SSH; root");
        var servers = Environments.ReadServers("SQL1; sql1; RDP; adm-t1\nDC1; dc1; RDP; adm-t0; tier0\nDC2; dc2; RDP; ; tier0\nWEB1; web1; SSH");
        await Environments.CreateAsync(_store, new("Contoso", true, null, null, accounts, servers), null);
        await _store.CreateCustomerAsync("Fabrikam");
        await ReloadAsync();
    }

    private async Task ReloadAsync() => _vault = await _store.LoadAsync();
    private Server Server(string name) => _vault.Servers.Single(s => s.Name == name);
    private Account Account(string name) => _vault.Accounts.Single(a => a.Name == name);
    private Folder Folder(string path)
    {
        Folder? at = null;
        foreach (var name in path.Split('/')) at = _vault.Folders.Single(f => f.CustomerId == _vault.Customers.Single(c => c.Name == "Contoso").Id && f.ParentId == at?.Id && f.Name == name);
        return at!;
    }

    [Fact]
    public async Task A_server_keeps_its_account_when_it_changes_tier()
    {
        await SetUpAsync();
        var target = Folder("Tier 1/Servers");
        var account = Server("DC1").DefaultAccountId;
        Assert.NotNull(account);
        await Folders.MoveAsync(_store, Server("DC1"), target.Id, _vault);
        await ReloadAsync();
        Assert.Equal((target.Id, account), (Server("DC1").FolderId, Server("DC1").DefaultAccountId));

        await Folders.MoveAsync(_store, Server("SQL1"), Folder("Tier 0/Servers").Id, _vault);
        await ReloadAsync();
        Assert.Equal(Account("adm-t1").Id, Server("SQL1").DefaultAccountId);
    }

    [Fact]
    public async Task Without_a_tier_0_the_tiers_are_not_shown()
    {
        var result = await Environments.CreateAsync(_store, new("Contoso", false, null, null, [], Environments.ReadServers("S1; s1\nS2; s2")), null);
        await _store.CreateFolderAsync(result.Customer.Id, null, "Berlin");
        await ReloadAsync();
        Assert.Equal(result.Customer.Id, Folders.OnlyTier(result.Customer.Id, _vault)?.Id);
        Assert.All(_vault.Servers, s => Assert.Equal(result.Customer.Id, s.FolderId));
        Assert.Equal(["Berlin"], Folders.TargetsFor(Server("S1"), _vault).Select(t => t.Path));
        await Folders.MoveAsync(_store, Server("S1"), Folder("Tier 1/Berlin").Id, _vault);
        await ReloadAsync();
        Assert.Equal(["Contoso"], Folders.TargetsFor(Server("S1"), _vault).Select(t => t.Path));

        await _store.CreateTier0FolderAsync(result.Customer);
        await ReloadAsync();
        Assert.Null(Folders.OnlyTier(result.Customer.Id, _vault));
    }

    [Fact]
    public async Task Only_an_empty_credentials_folder_is_a_leftover()
    {
        await SetUpAsync();
        var old = await _store.CreateFolderAsync(Server("DC1").CustomerId, Folder("Tier 0").Id, "Credentials");
        await ReloadAsync();
        Assert.True(Folders.IsLeftover(old, _vault));
        Assert.False(Folders.IsLeftover(Folder("Tier 0/Servers"), _vault));
        await _store.SaveAccountAsync(new Account { CustomerId = old.CustomerId, FolderId = old.Id, Name = "old", UserName = "old" }, null);
        await ReloadAsync();
        Assert.False(Folders.IsLeftover(old, _vault));
    }

    [Fact]
    public async Task Targets_stay_in_the_customer()
    {
        await SetUpAsync();
        var fabrikam = await _store.CreateFolderAsync(_vault.Customers.Single(c => c.Name == "Fabrikam").Id, null, "Other");
        await ReloadAsync();
        Assert.Equal(new[] { "Tier 0", "Tier 1", "Tier 1 / Servers" }, Folders.TargetsFor(Server("DC1"), _vault).Select(t => t.Path));
        await Assert.ThrowsAsync<RuleException>(() => Folders.MoveAsync(_store, Server("DC1"), fabrikam.Id, _vault));
        await Assert.ThrowsAsync<RuleException>(() => Folders.MoveAsync(_store, Folder("Tier 1/Servers"), fabrikam.Id, _vault));
    }

    [Fact]
    public async Task A_folder_moves_with_its_content()
    {
        await SetUpAsync();
        var prod = await _store.CreateFolderAsync(Server("DC1").CustomerId, Folder("Tier 0/Servers").Id, "Prod");
        var inner = await _store.CreateFolderAsync(prod.CustomerId, prod.Id, "Inner");
        await ReloadAsync();
        await Folders.MoveAsync(_store, Server("DC1"), inner.Id, _vault);
        var own = await _store.SaveAccountAsync(new Account { CustomerId = prod.CustomerId, FolderId = prod.Id, Name = "own", UserName = "own" }, null);
        await _store.SaveServerAsync(Server("DC2") with { FolderId = prod.Id, DefaultAccountId = own.Id });
        await ReloadAsync();

        await Assert.ThrowsAsync<RuleException>(() => Folders.MoveAsync(_store, prod, inner.Id, _vault));   // into itself
        await Assert.ThrowsAsync<RuleException>(() => Folders.MoveAsync(_store, prod, prod.ParentId, _vault)); // already there
        await Assert.ThrowsAsync<RuleException>(() => Folders.MoveAsync(_store, Folder("Tier 0"), Folder("Tier 1").Id, _vault));
        await Assert.ThrowsAsync<RuleException>(() => Folders.MoveAsync(_store, Folder("Tier 0/Servers"), Folder("Tier 1").Id, _vault)); // the name is taken

        await Folders.MoveAsync(_store, prod, Folder("Tier 1/Servers").Id, _vault);
        await ReloadAsync();
        Assert.Equal(inner.Id, Folder("Tier 1/Servers/Prod/Inner").Id);
        Assert.Equal(inner.Id, Server("DC1").FolderId);
        Assert.Equal((Account("adm-t0").Id, own.Id), (Server("DC1").DefaultAccountId, Server("DC2").DefaultAccountId));
    }

    [Fact]
    public async Task Renaming_keeps_names_apart()
    {
        await SetUpAsync();
        var prod = await _store.CreateFolderAsync(Server("SQL1").CustomerId, Folder("Tier 1/Servers").Id, "Prod");
        await _store.CreateFolderAsync(prod.CustomerId, prod.ParentId, "Dev");
        await ReloadAsync();
        await Assert.ThrowsAsync<RuleException>(() => Folders.RenameAsync(_store, prod, "dev", _vault));
        await Assert.ThrowsAsync<RuleException>(() => Folders.RenameAsync(_store, prod, " ", _vault));
        await Assert.ThrowsAsync<RuleException>(() => Folders.RenameAsync(_store, Folder("Tier 0"), "Top", _vault));
        await Folders.RenameAsync(_store, prod, "PROD ", _vault);
        await ReloadAsync();
        Assert.Equal(prod.Id, Folder("Tier 1/Servers/PROD").Id);
    }

    [Fact]
    public async Task Servers_use_the_default_account_of_the_nearest_folder()
    {
        await SetUpAsync();
        Assert.Null(Rules.DefaultAccount(Server("DC2"), _vault));
        await Folders.SetDefaultAsync(_store, Folder("Tier 0"), Account("adm-t0").Id, false, _vault);
        await Folders.SetDefaultAsync(_store, Folder("Tier 1"), Account("root").Id, false, _vault);
        await ReloadAsync();
        await Folders.SetDefaultAsync(_store, Folder("Tier 1/Servers"), Account("adm-t1").Id, false, _vault);
        await ReloadAsync();
        Assert.Equal("adm-t0", Rules.DefaultAccount(Server("DC2"), _vault)?.Name);
        Assert.Equal("root", Rules.DefaultAccount(Server("WEB1"), _vault)?.Name);  // the nearest one is for RDP
        await Folders.MoveAsync(_store, Server("DC2"), Folder("Tier 1/Servers").Id, _vault);
        await ReloadAsync();
        Assert.Equal("adm-t1", Rules.DefaultAccount(Server("DC2"), _vault)?.Name);

        // Any account of the environment can be the default in any tier.
        await Folders.SetDefaultAsync(_store, Folder("Tier 1/Servers"), Account("adm-t0").Id, false, _vault);
        await ReloadAsync();
        Assert.Equal("adm-t0", Rules.DefaultAccount(Server("DC2"), _vault)?.Name);
    }

    [Fact]
    public async Task A_servers_own_account_wins_until_it_is_replaced()
    {
        await SetUpAsync();
        var other = await _store.SaveAccountAsync(new Account { CustomerId = Server("SQL1").CustomerId, IsOwn = true, Name = "other", UserName = "other" }, null);
        await _store.SaveServerAsync(Server("WEB1") with { DefaultAccountId = Account("root").Id });
        await ReloadAsync();
        await Folders.SetDefaultAsync(_store, Folder("Tier 1/Servers"), other.Id, false, _vault);
        await ReloadAsync();
        Assert.Equal("adm-t1", Rules.DefaultAccount(Server("SQL1"), _vault)?.Name);
        await Folders.SetDefaultAsync(_store, Folder("Tier 1/Servers"), other.Id, true, _vault);
        await ReloadAsync();
        Assert.Equal("other", Rules.DefaultAccount(Server("SQL1"), _vault)?.Name);
        Assert.Equal("root", Rules.DefaultAccount(Server("WEB1"), _vault)?.Name);  // an RDP account can't replace an SSH account
    }
}