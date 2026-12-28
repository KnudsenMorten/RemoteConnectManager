using Rcm.Core;
using Xunit;

namespace Rcm.Core.Tests;

public partial class OwnLoginsTests
{
    private static async Task<(MemoryStore Store, Customer Customer, Folder Tier0, Account Shared)> ContosoAsync()
    {
        var store = new MemoryStore();
        var contoso = await store.CreateCustomerAsync("Contoso");
        var tier0 = await store.CreateTier0FolderAsync(contoso);
        var shared = await store.SaveAccountAsync(new Account { CustomerId = contoso.Id, Name = "con-admin", UserName = "con-admin", Domain = "CONTOSO" }, new Secret("a"));
        await store.SaveServerAsync(new Server { CustomerId = contoso.Id, Name = "APP1", Address = "app1.contoso.example", DefaultAccountId = shared.Id });
        await store.SaveServerAsync(new Server { CustomerId = contoso.Id, FolderId = tier0.Id, Name = "DC1", Address = "dc1.contoso.example" });
        await store.SaveServerAsync(new Server { CustomerId = contoso.Id, Name = "WEB1", Address = "web1.contoso.example", Protocol = Protocol.Ssh });
        return (store, contoso, tier0, shared);
    }

    private static Account Mine(Customer customer, string user = "someone@contoso.example") =>
        new() { CustomerId = customer.Id, Name = user, UserName = user, IsOwn = true, IsMyDefault = true };

    private static async Task<string?> DefaultOf(MemoryStore store, string server)
    {
        var vault = await store.LoadAsync();
        return Rules.DefaultAccount(vault.Servers.Single(s => s.Name == server), vault)?.UserName;
    }

    [Fact]
    public async Task My_login_goes_before_the_shared_default_in_every_tier_but_not_on_SSH()
    {
        var (store, contoso, _, _) = await ContosoAsync();
        Assert.Equal("con-admin", await DefaultOf(store, "APP1"));
        await OwnLogins.SaveAsync(store, Mine(contoso), new Secret("b"), await store.LoadAsync());
        Assert.Equal("someone@contoso.example", await DefaultOf(store, "APP1"));
        Assert.Equal("someone@contoso.example", await DefaultOf(store, "DC1"));
        Assert.Null(await DefaultOf(store, "WEB1"));
    }

    [Fact]
    public async Task An_own_login_chosen_for_a_server_goes_before_my_default()
    {
        var (store, contoso, _, _) = await ContosoAsync();
        var special = await OwnLogins.SaveAsync(store, Mine(contoso, "special@contoso.example") with { IsMyDefault = false }, new Secret("c"), await store.LoadAsync());
        await OwnLogins.SaveAsync(store, Mine(contoso), new Secret("b"), await store.LoadAsync());
        await store.SaveServerAsync((await store.LoadAsync()).Servers.Single(s => s.Name == "APP1") with { DefaultAccountId = special.Id });
        Assert.Equal("special@contoso.example", await DefaultOf(store, "APP1"));
    }

    [Fact]
    public async Task The_same_login_is_updated_and_only_one_is_the_default()
    {
        var (store, contoso, _, _) = await ContosoAsync();
        var first = await OwnLogins.SaveAsync(store, Mine(contoso), new Secret("old"), await store.LoadAsync());
        var again = await OwnLogins.SaveAsync(store, Mine(contoso, "Someone@Contoso.example"), new Secret("new"), await store.LoadAsync());
        Assert.Equal(first.Id, again.Id);
        Assert.Equal("new", (await store.GetSecretAsync(first.Id)).Password);
        await OwnLogins.SaveAsync(store, Mine(contoso, "other@contoso.example"), new Secret("x"), await store.LoadAsync());
        Assert.Equal("other@contoso.example", Assert.Single((await store.LoadAsync()).Accounts, a => a.IsMyDefault).UserName);
    }

    [Fact]
    public async Task An_own_login_is_refused_in_another_environment()
    {
        var (store, contoso, _, _) = await ContosoAsync();
        var fabrikam = await store.CreateCustomerAsync("Fabrikam");
        var server = await store.SaveServerAsync(new Server { CustomerId = fabrikam.Id, Name = "FAB1", Address = "fab1.example" });
        var mine = await OwnLogins.SaveAsync(store, Mine(contoso), new Secret("b"), await store.LoadAsync());
        Assert.Throws<RuleException>(() => Rules.Prepare(server, mine));
        Assert.Null(await DefaultOf(store, "FAB1"));
    }

    [Fact]
    public async Task Access_to_servers_is_refused_until_the_accounts_are_personal()
    {
        var (store, contoso, tier0, shared) = await ContosoAsync();
        await store.SaveAccountAsync(new Account { CustomerId = contoso.Id, FolderId = tier0.Id, Name = "adm-t0", UserName = "adm-t0" }, new Secret("t0"));
        var vault = await store.LoadAsync();
        var tier1 = vault.Folders.Single(f => f.Id == contoso.Id);
        Assert.Throws<RuleException>(() => OwnLogins.CheckAccess(tier1, vault));
        Assert.Throws<RuleException>(() => OwnLogins.CheckAccess(tier0, vault));
        await Assert.ThrowsAsync<RuleException>(() => Environments.CreateAsync(store, new EnvironmentPlan("Contoso", true, "t1", null, [], []), contoso));

        Assert.Equal(2, await OwnLogins.MakePersonalAsync(store, OwnLogins.InFolder(vault), vault));
        vault = await store.LoadAsync();
        OwnLogins.CheckAccess(tier1, vault);
        OwnLogins.CheckAccess(tier0, vault);
        Assert.Empty(OwnLogins.InFolder(vault));
        // The server and the password follow along.
        Assert.Equal("con-admin", await DefaultOf(store, "APP1"));
        Assert.Equal("a", (await store.GetSecretAsync(shared.Id)).Password);
        Assert.Contains(Folders.AccountsFor(tier1, vault), a => a.Name == "adm-t0");
    }

    [Fact]
    public async Task Only_accounts_that_nobody_else_has_are_moved_without_asking()
    {
        var (store, contoso, _, shared) = await ContosoAsync();
        await OwnLogins.SaveAsync(store, Mine(contoso) with { OnlyIHaveIt = true }, new Secret("b"), await store.LoadAsync());
        Assert.Empty(OwnLogins.MovedByItself(await store.LoadAsync()));
        await store.SaveAccountAsync(shared with { OnlyIHaveIt = true }, null);
        Assert.Equal(["con-admin"], OwnLogins.MovedByItself(await store.LoadAsync()).Select(a => a.Name));
    }

    /// <summary>What a colleague sees: the same servers, an own login, and only the accounts that were given to them.</summary>
    private static VaultSnapshot ColleagueSees(VaultSnapshot vault, Customer contoso, params Account[] given) =>
        vault with { Accounts = [Mine(contoso) with { Id = "mine" }, .. given.Select(a => a with { IsOwn = false, IsMyDefault = false, IsDelegated = true })] };

    [Fact]
    public async Task A_colleague_uses_an_own_login_except_where_an_account_was_shared()
    {
        var (store, contoso, _, _) = await ContosoAsync();
        var local = await OwnLogins.SaveAsync(store, new Account { CustomerId = contoso.Id, Name = "dmz-local", UserName = "dmz-local", Type = AccountType.Local }, new Secret("l"), await store.LoadAsync());
        await store.SaveServerAsync(new Server { CustomerId = contoso.Id, Name = "DMZ1", Address = "dmz1.contoso.example", DefaultAccountId = local.Id });
        string? Default(VaultSnapshot vault, string server) => Rules.DefaultAccount(vault.Servers.Single(s => s.Name == server), vault)?.UserName;

        var without = ColleagueSees(await store.LoadAsync(), contoso);
        Assert.Equal(("someone@contoso.example", "someone@contoso.example"), (Default(without, "DMZ1"), Default(without, "APP1")));
        var with = ColleagueSees(await store.LoadAsync(), contoso, local);
        Assert.Equal(("dmz-local", "someone@contoso.example"), (Default(with, "DMZ1"), Default(with, "APP1")));
        Assert.DoesNotContain(Folders.AccountsFor(with.Folders.Single(f => f.Id == contoso.Id), with), a => a.IsDelegated);
    }
}
