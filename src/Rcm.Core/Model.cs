namespace Rcm.Core;

public enum Protocol { Rdp, Ssh }

public enum AccountType { ActiveDirectory, Local, EntraId, SshPassword, SshKey }

public sealed record Customer(string Id, string Name);

/// <param name="IsTier0">Shared on its own in Keeper, so other people can have access than to the rest of the customer.</param>
/// <param name="DefaultAccountId">Used by servers in the folder that have no default account of their own.</param>
public sealed record Folder(string Id, string CustomerId, string? ParentId, string Name, bool IsTier0 = false, string? DefaultAccountId = null)
{
    /// <summary>Tier 0 or Tier 1 itself: a shared folder in Keeper that stays where it is.</summary>
    public bool IsTier => IsTier0 || Id == CustomerId;
}

public sealed record Server
{
    public string Id { get; init; } = "";
    public required string CustomerId { get; init; }
    public string? FolderId { get; init; }
    public required string Name { get; init; }
    public required string Address { get; init; }
    public Protocol Protocol { get; init; }
    public int Port { get; init; }
    public string? DefaultAccountId { get; init; }
    public bool AllowClipboard { get; init; }
    public bool AllowDrives { get; init; }
    public bool RestrictedAdmin { get; init; }

    /// <summary>SHA-256 fingerprint of the SSH host key, saved on the first connection.</summary>
    public string? HostKey { get; init; }

    public int EffectivePort => Port > 0 ? Port : Protocol == Protocol.Ssh ? 22 : 3389;
}

public sealed record Account
{
    public string Id { get; init; } = "";
    public required string CustomerId { get; init; }
    public string? FolderId { get; init; }
    public required string Name { get; init; }
    public AccountType Type { get; init; }
    public required string UserName { get; init; }
    public string Domain { get; init; } = "";

    /// <summary>Ask for Windows Hello when the account is used. HelloCheck decides how often. Meant for tier 0.</summary>
    public bool ConfirmEachUse { get; init; }

    /// <summary>Personal: stored in the user's own vault, also when the environment is shared. Every new account is.</summary>
    public bool IsOwn { get; init; }

    /// <summary>In an environment's folder that nobody else has access to, and owned by the user. Nobody loses it when it is made personal.</summary>
    public bool OnlyIHaveIt { get; init; }

    /// <summary>The user's own account that other people have been given.</summary>
    public bool IsShared { get; init; }

    /// <summary>Somebody else's account that this user has been given. Only its owner can change it.</summary>
    public bool IsDelegated { get; init; }

    /// <summary>Used by the user before the shared default accounts, on Tier 1 servers. Only for the user's own accounts.</summary>
    public bool IsMyDefault { get; init; }
}

/// <summary>A password or key. Printing it never reveals the value.</summary>
public sealed class Secret(string? password, string? privateKey = null)
{
    public string? Password { get; } = password;
    public string? PrivateKey { get; } = privateKey;
    public bool IsEmpty => string.IsNullOrEmpty(Password) && string.IsNullOrEmpty(PrivateKey);
    public override string ToString() => IsEmpty ? "(empty)" : "(hidden)";
}

public sealed record VaultSnapshot(
    IReadOnlyList<Customer> Customers,
    IReadOnlyList<Folder> Folders,
    IReadOnlyList<Server> Servers,
    IReadOnlyList<Account> Accounts)
{
    public static readonly VaultSnapshot Empty = new([], [], [], []);
}

/// <summary>Where customers, servers and accounts are stored. Keeper in daily use, memory in demo mode.</summary>
public partial interface IVaultStore : IAsyncDisposable
{
    string SignedInAs { get; }

    /// <summary>The steps that were really passed at this sign-in, in order. Shown to the user, so never add one that wasn't.</summary>
    IReadOnlyList<string> PassedSteps { get; }

    /// <summary>The Keeper data centre, or empty when it isn't Keeper.</summary>
    string DataCentre { get; }

    /// <summary>Whether Keeper answers right now.</summary>
    Task<bool> IsReachableAsync();

    /// <param name="full">Reads everything again. Otherwise only what has changed since last time.</param>
    Task<VaultSnapshot> LoadAsync(bool full = false);

    /// <summary>Checks the master password of the signed-in user. It isn't stored or sent.</summary>
    bool IsMasterPassword(string password);

    /// <summary>False when the company's settings in Keeper block offline use.</summary>
    bool AllowsOffline { get; }

    /// <summary>When Keeper says the master password was last changed. Null when it doesn't say.</summary>
    double? PasswordChanged { get; }
    Task<Secret> GetSecretAsync(string accountId);
    /// <summary>Creates the customer with its Tier 1 folder, which has the same id as the customer.</summary>
    Task<Customer> CreateCustomerAsync(string name);

    /// <summary>Gives a customer from an earlier version of RCM the folders that new customers get.</summary>
    Task ArrangeAsync(Customer customer);
    Task<Folder> CreateFolderAsync(string customerId, string? parentId, string name);
    Task<Folder> CreateTier0FolderAsync(Customer customer);
    /// <summary>Moves an account from the environment's folder to the user's own vault. Everybody else loses it.</summary>
    Task KeepForMyselfAsync(Account account);

    Task RenameFolderAsync(Folder folder, string name);

    /// <summary>Moves the folder with everything in it. Without a parent it goes to the customer itself.</summary>
    Task MoveFolderAsync(Folder folder, string? parentId);
    Task SetFolderDefaultAsync(Folder folder, string? accountId);
    Task MoveServerAsync(Server server, string? folderId);
    Task<Server> SaveServerAsync(Server server);

    /// <summary>Adds many new servers at once. Returns how many were saved.</summary>
    Task<int> AddServersAsync(IReadOnlyList<Server> servers);

    /// <summary>Saves the account. A null secret leaves the stored one unchanged.</summary>
    Task<Account> SaveAccountAsync(Account account, Secret? secret);
    Task DeleteServerAsync(string serverId);
    Task DeleteAccountAsync(string accountId);
}

/// <summary>A connection or change that the security rules refuse. The message is shown to the user.</summary>
public sealed class RuleException(string message) : Exception(message);
