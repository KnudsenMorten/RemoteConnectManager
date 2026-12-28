namespace Rcm.Core;

/// <summary>
/// Every account is personal, so several people can share the servers of an environment and still sign in as themselves.
/// The owner can give a single account to chosen people. Each account belongs to one environment.
/// </summary>
public static class OwnLogins
{
    /// <summary>The same in every tier.</summary>
    public static Account? DefaultFor(Server server, VaultSnapshot vault) =>
        Rules.AccountsFor(server, vault).FirstOrDefault(a => a is { IsOwn: true, IsMyDefault: true });

    /// <summary>Saves the login. The same user name is updated, not added twice, and there is one default for RDP and one for SSH.</summary>
    public static async Task<Account> SaveAsync(IVaultStore store, Account login, Secret? secret, VaultSnapshot vault)
    {
        Rules.Validate(login);
        if (vault.Customers.All(c => c.Id != login.CustomerId)) throw new RuleException("The environment no longer exists. Choose Sync.");
        var own = vault.Accounts.Where(a => a.IsOwn && a.CustomerId == login.CustomerId).ToList();
        if (login.Id == "" && own.FirstOrDefault(a => a.Type == login.Type && Same(a.UserName, login.UserName) && Same(a.Domain, login.Domain)) is { } known)
            login = known with { IsMyDefault = known.IsMyDefault || login.IsMyDefault, ConfirmEachUse = known.ConfirmEachUse || login.ConfirmEachUse };
        var saved = await store.SaveAccountAsync(login with { IsOwn = true, FolderId = null }, secret);
        if (saved.IsMyDefault)
            foreach (var other in own.Where(a => a.IsMyDefault && a.Id != saved.Id && IsSsh(a) == IsSsh(saved)))
                await store.SaveAccountAsync(other with { IsMyDefault = false }, null);
        return saved;
    }

    /// <summary>Accounts from earlier versions. They lie in the environment's folder, so everybody with access to it gets them.</summary>
    public static IReadOnlyList<Account> InFolder(VaultSnapshot vault, string? customerId = null) =>
        [.. vault.Accounts.Where(a => a is { IsOwn: false, IsDelegated: false } && (customerId is null || a.CustomerId == customerId))];

    /// <summary>The ones RCM makes personal by itself after unlock. Where somebody else has access, the user must choose it.</summary>
    public static IReadOnlyList<Account> MovedByItself(VaultSnapshot vault) => [.. InFolder(vault).Where(a => a.OnlyIHaveIt)];

    /// <summary>Access to servers must never give away accounts, so they are made personal first.</summary>
    public static void CheckAccess(Folder tier, VaultSnapshot vault)
    {
        var there = InFolder(vault, tier.CustomerId).Count(a => Environments.IsInTier0(a.FolderId, vault.Folders) == tier.IsTier0);
        if (there > 0) throw new RuleException($"{tier.Name} still holds {there} accounts, and everybody with access would get them. Right-click the environment and choose \"Make accounts personal\" first.");
    }

    /// <summary>Makes the accounts personal one by one. Stops at the first problem, and can be run again.</summary>
    public static async Task<int> MakePersonalAsync(IVaultStore store, IReadOnlyList<Account> accounts, VaultSnapshot vault, IProgress<string>? progress = null)
    {
        var done = 0;
        foreach (var account in accounts)
        {
            progress?.Report($"{account.Name}, {done} of {accounts.Count} done");
            try { await store.KeepForMyselfAsync(account); }
            catch (Exception e) { throw new RuleException($"{account.Name}: {e.Message}\n\n{done} of {accounts.Count} accounts are personal now. Nothing is lost. Try again to continue."); }
            done++;
        }
        return done;
    }

    private static bool IsSsh(Account account) => account.Type is AccountType.SshKey or AccountType.SshPassword;
    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
