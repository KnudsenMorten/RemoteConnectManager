namespace Rcm.Core;

/// <summary>A place to move something to. Without a folder it is the customer itself.</summary>
public sealed record MoveTarget(string? FolderId, string Path);

/// <summary>Moving, renaming and default accounts. Everything stays inside its own customer.</summary>
public static class Folders
{
    public static IReadOnlyList<MoveTarget> TargetsFor(Server server, VaultSnapshot vault) =>
        Targets(server.CustomerId, vault, f => f.Id != server.FolderId && !Same(f.Name, Environments.CredentialsFolder), server.FolderId is not null);

    public static IReadOnlyList<MoveTarget> TargetsFor(Folder folder, VaultSnapshot vault)
    {
        if (folder.IsTier) return [];
        var inside = Below(folder.Id, vault);
        return Targets(folder.CustomerId, vault, f => f.Id != folder.ParentId && !inside.Contains(f.Id), folder.ParentId is not null);
    }

    /// <summary>
    /// Many work without tiers. An environment with only one is shown without it: the servers are directly in the environment.
    /// Null when there is a Tier 0, so both are shown.
    /// </summary>
    public static Folder? OnlyTier(string customerId, VaultSnapshot vault) =>
        vault.Folders.Where(f => f.CustomerId == customerId && f.IsTier).ToList() is [{ IsTier0: false, ParentId: null } only] ? only : null;

    /// <summary>An empty Credentials folder from an earlier version. Accounts are personal now, so nothing goes in it any more.</summary>
    public static bool IsLeftover(Folder folder, VaultSnapshot vault) => Same(folder.Name, Environments.CredentialsFolder) && !folder.IsTier
        && vault.Folders.All(f => f.ParentId != folder.Id) && vault.Servers.All(s => s.FolderId != folder.Id) && vault.Accounts.All(a => a.FolderId != folder.Id);

    public static async Task MoveAsync(IVaultStore store, Server server, string? target, VaultSnapshot vault)
    {
        if (TargetsFor(server, vault).All(t => t.FolderId != target)) throw new RuleException($"{server.Name} can't be moved there.");
        await store.MoveServerAsync(server, target);
    }

    /// <summary>Moves the folder with everything in it.</summary>
    public static async Task MoveAsync(IVaultStore store, Folder folder, string? target, VaultSnapshot vault)
    {
        if (TargetsFor(folder, vault).All(t => t.FolderId != target)) throw new RuleException($"{folder.Name} can't be moved there.");
        CheckName(folder, target, folder.Name, vault);
        await store.MoveFolderAsync(folder, target);
    }

    public static async Task RenameAsync(IVaultStore store, Folder folder, string name, VaultSnapshot vault)
    {
        name = name.Trim();
        if (name == "") throw new RuleException("Enter a name.");
        if (folder.IsTier) throw new RuleException($"{folder.Name} can't be renamed.");
        CheckName(folder, folder.ParentId, name, vault);
        await store.RenameFolderAsync(folder, name);
    }

    /// <summary>Accounts that may be the default of a folder.</summary>
    public static IReadOnlyList<Account> AccountsFor(Folder folder, VaultSnapshot vault) =>
        [.. vault.Accounts.Where(a => a.CustomerId == folder.CustomerId && !a.IsDelegated).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <param name="replace">Servers in the folder that have their own default account use the folder's instead.</param>
    public static async Task SetDefaultAsync(IVaultStore store, Folder folder, string? accountId, bool replace, VaultSnapshot vault)
    {
        var account = AccountsFor(folder, vault).FirstOrDefault(a => a.Id == accountId);
        if (accountId is not null && account is null) throw new RuleException("This account can't be the default of the folder.");
        await store.SetFolderDefaultAsync(folder, accountId);
        if (!replace || account is null) return;
        var inside = Below(folder.Id, vault);
        foreach (var server in vault.Servers.Where(s => s.DefaultAccountId is not null && s.FolderId is { } id && inside.Contains(id) && Rules.Fits(account.Type, s.Protocol)))
            await store.SaveServerAsync(server with { DefaultAccountId = null });
    }

    /// <summary>The default of the nearest folder that has one for this kind of server.</summary>
    public static Account? InheritedAccount(Server server, VaultSnapshot vault)
    {
        var seen = new HashSet<string>();
        var id = server.FolderId;
        while (id is not null && seen.Add(id) && vault.Folders.FirstOrDefault(f => f.Id == id && f.CustomerId == server.CustomerId) is { } folder)
        {
            if (folder.DefaultAccountId is { } wanted && AccountsFor(folder, vault).FirstOrDefault(a => a.Id == wanted && Rules.Fits(a.Type, server.Protocol)) is { } account) return account;
            id = folder.ParentId;
        }
        return null;
    }

    private static List<MoveTarget> Targets(string customerId, VaultSnapshot vault, Func<Folder, bool> allowed, bool top)
    {
        var found = vault.Folders.Where(f => f.CustomerId == customerId && allowed(f)).Select(f => new MoveTarget(f.Id, PathOf(f, vault)))
            .OrderBy(t => t.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (top && vault.Folders.All(f => f.Id != customerId)) found.Insert(0, new(null, vault.Customers.FirstOrDefault(c => c.Id == customerId)?.Name ?? ""));
        return found;
    }

    private static string PathOf(Folder folder, VaultSnapshot vault)
    {
        var hidden = OnlyTier(folder.CustomerId, vault)?.Id;
        if (folder.Id == hidden) return vault.Customers.FirstOrDefault(c => c.Id == folder.CustomerId)?.Name ?? folder.Name;
        var (path, seen) = (folder.Name, new HashSet<string> { folder.Id });
        while (folder.ParentId is { } id && id != hidden && seen.Add(id) && vault.Folders.FirstOrDefault(f => f.Id == id) is { } parent) (folder, path) = (parent, parent.Name + " / " + path);
        return path;
    }

    /// <summary>The folder and every folder in it.</summary>
    private static HashSet<string> Below(string folderId, VaultSnapshot vault)
    {
        var found = new HashSet<string> { folderId };
        while (vault.Folders.Where(f => f.ParentId is { } p && found.Contains(p)).Count(f => found.Add(f.Id)) > 0) { }
        return found;
    }

    private static void CheckName(Folder folder, string? parentId, string name, VaultSnapshot vault)
    {
        if (vault.Folders.Any(f => f.Id != folder.Id && f.CustomerId == folder.CustomerId && f.ParentId == parentId && Same(f.Name, name)))
            throw new RuleException($"There is already a folder called {name} there.");
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}