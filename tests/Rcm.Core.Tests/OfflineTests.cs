using System.Text;
using Rcm.Core;
using Xunit;

public sealed class OfflineTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Directory.CreateTempSubdirectory("rcm-offline").FullName;
    private string File => Path.Combine(_folder, "offline.dat");
    // Stands in for Windows' own protection, so these tests see what is under it.
    private OfflineCopy Open() => new(File, b => b, b => b);
    public void Dispose() => Directory.Delete(_folder, true);

    private async Task<(OfflineCopy Copy, MemoryStore Store, VaultSnapshot Vault, Account Account)> TurnOnAsync()
    {
        var store = await MemoryStore.CreateDemoAsync();
        var vault = await store.LoadAsync();
        var account = await store.SaveAccountAsync(vault.Accounts.First(a => a.Type != AccountType.EntraId), new Secret("Very-Secret-1", "the key"));
        vault = await store.LoadAsync();
        var copy = Open();
        await copy.TurnOnAsync(store, "demo");
        await copy.SaveAsync(store, vault, Now);
        return (copy, store, vault, account);
    }

    [Fact]
    public async Task The_copy_holds_everything_and_can_only_be_used()
    {
        var (_, _, vault, account) = await TurnOnAsync();
        var store = Open().Open("demo", Now.AddDays(6));
        var read = await store.LoadAsync();
        Assert.Equal(vault.Servers, read.Servers);
        Assert.Equal(vault.Accounts, read.Accounts);
        Assert.Equal(vault.Folders, read.Folders);
        Assert.Equal(vault.Customers, read.Customers);
        var secret = await store.GetSecretAsync(account.Id);
        Assert.Equal(("Very-Secret-1", "the key"), (secret.Password, secret.PrivateKey));
        Assert.True(store.IsMasterPassword("demo"));
        Assert.False(store.IsMasterPassword("wrong"));
        foreach (var method in typeof(IVaultStore).GetMethods().Where(m => typeof(Task).IsAssignableFrom(m.ReturnType) && m.Name is not ("LoadAsync" or "GetSecretAsync" or "IsReachableAsync")))
        {
            var refused = Assert.Throws<System.Reflection.TargetInvocationException>(() => method.Invoke(store, method.GetParameters().Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray()));
            Assert.IsType<RuleException>(refused.InnerException);
        }
    }

    [Fact]
    public async Task Nothing_in_the_file_is_readable()
    {
        var (_, _, vault, account) = await TurnOnAsync();
        var file = Encoding.UTF8.GetString(System.IO.File.ReadAllBytes(File));
        foreach (var text in new[] { "Very-Secret-1", vault.Servers[0].Address, vault.Servers[0].Name, account.UserName, "\"demo\"" }) Assert.DoesNotContain(text, file);
        Assert.Contains("master password", Assert.Throws<RuleException>(() => Open().Open("wrong", Now)).Message);
        Assert.Throws<RuleException>(() => Open().Open("", Now));
    }

    [Fact]
    public async Task It_ends_after_seven_days_and_the_passwords_are_removed()
    {
        var (_, store, vault, _) = await TurnOnAsync();
        var size = new FileInfo(File).Length;
        Assert.Throws<RuleException>(() => Open().Open("demo", Now.AddDays(7)));
        // The clock was turned back.
        Assert.False(Open().CanOpen(Now.AddHours(-1)));
        var copy = Open();
        copy.DropExpired(Now.AddDays(6));
        Assert.Equal(size, new FileInfo(File).Length);
        copy.DropExpired(Now.AddDays(8));
        Assert.True(new FileInfo(File).Length < size);
        Assert.False(Open().CanOpen(Now));
        // It is still on, so the next sync makes a new one without the master password.
        await copy.SaveAsync(store, vault, Now.AddDays(8));
        Assert.Equal(vault.Servers, (await Open().Open("demo", Now.AddDays(9)).LoadAsync()).Servers);
    }

    [Fact]
    public async Task A_copy_made_to_look_younger_is_refused()
    {
        await TurnOnAsync();
        var text = System.IO.File.ReadAllText(File);
        var changed = text.Replace("2026-12-27T12:00:00Z", "2027-01-20T12:00:00Z");
        Assert.NotEqual(text, changed);
        System.IO.File.WriteAllText(File, changed);
        Assert.Contains("changed", Assert.Throws<RuleException>(() => Open().Open("demo", new(2027, 1, 21, 12, 0, 0, DateTimeKind.Utc))).Message);
    }

    [Fact]
    public async Task It_follows_Keeper()
    {
        var (copy, store, _, _) = await TurnOnAsync();
        Assert.Null(copy.Follow(store));
        store.PasswordChanged = 2;
        Assert.Contains("master password was changed", copy.Follow(store));
        Assert.False(System.IO.File.Exists(File));
        await copy.TurnOnAsync(store, "demo");
        store.AllowsOffline = false;
        Assert.Contains("don't allow", copy.Follow(store));
        Assert.False(System.IO.File.Exists(File));
        await Assert.ThrowsAsync<RuleException>(() => copy.TurnOnAsync(store, "demo"));
    }

    [Fact]
    public async Task It_is_off_until_it_is_turned_on_with_the_right_password()
    {
        var store = await MemoryStore.CreateDemoAsync();
        var copy = Open();
        await copy.SaveAsync(store, await store.LoadAsync(), Now);
        await Assert.ThrowsAsync<RuleException>(() => copy.TurnOnAsync(store, "wrong"));
        Assert.Empty(Directory.GetFiles(_folder));
        await copy.TurnOnAsync(store, "demo");
        copy.TurnOff();
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Working_offline_never_renews_the_copy()
    {
        var (copy, _, vault, _) = await TurnOnAsync();
        await copy.SaveAsync(copy.Open("demo", Now), vault, Now.AddDays(5));
        Assert.Equal(Now, copy.SavedAt);
    }
}
