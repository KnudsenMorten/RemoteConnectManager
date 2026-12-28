using System.Net;

namespace Rcm.Core;

/// <summary>What the RDP or SSH client needs to sign in.</summary>
public sealed record SignIn(string UserName, string Domain, bool UseEntra, bool RestrictedAdmin);

public static class Rules
{
    public static bool Fits(AccountType type, Protocol protocol) => protocol == Protocol.Ssh
        ? type is AccountType.SshKey or AccountType.SshPassword
        : type is AccountType.ActiveDirectory or AccountType.Local or AccountType.EntraId;

    /// <summary>Accounts that may be used on a server: same customer, right kind.</summary>
    public static IReadOnlyList<Account> AccountsFor(Server server, VaultSnapshot vault) =>
        [.. vault.Accounts
            .Where(a => a.CustomerId == server.CustomerId && Fits(a.Type, server.Protocol))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>
    /// The server's own default account, or else the one of its folder. When that is somebody's personal account that the user
    /// doesn't have, the user's own default is used. An account in the environment's folder also comes after the user's own.
    /// </summary>
    public static Account? DefaultAccount(Server server, VaultSnapshot vault)
    {
        var set = server.DefaultAccountId is null ? Folders.InheritedAccount(server, vault) : AccountsFor(server, vault).FirstOrDefault(a => a.Id == server.DefaultAccountId);
        return set is { IsOwn: true } or { IsDelegated: true } ? set : OwnLogins.DefaultFor(server, vault) ?? set;
    }

    /// <summary>Checks every rule, right before a secret is fetched.</summary>
    public static SignIn Prepare(Server server, Account account)
    {
        if (account.CustomerId != server.CustomerId)
            throw new RuleException($"{account.Name} belongs to another environment and can't be used on {server.Name}.");
        if (!Fits(account.Type, server.Protocol))
            throw new RuleException($"{account.Name} can't be used for {(server.Protocol == Protocol.Ssh ? "SSH" : "RDP")}.");
        if (string.IsNullOrWhiteSpace(server.Address))
            throw new RuleException($"{server.Name} has no address.");
        if (string.IsNullOrWhiteSpace(account.UserName))
            throw new RuleException($"{account.Name} has no user name.");

        var isAddress = IPAddress.TryParse(server.Address, out _);
        switch (account.Type)
        {
            case AccountType.EntraId:
                if (isAddress)
                    throw new RuleException("Entra ID web sign-in needs the server's name. An IP address doesn't work.");
                return new(account.UserName, "", true, false);

            case AccountType.ActiveDirectory:
                var (user, domain) = Split(account.UserName, account.Domain);
                return new(user, domain, false, server.RestrictedAdmin);

            case AccountType.Local:
                // The computer name makes Windows look the account up on the server itself.
                return new(account.UserName, isAddress ? "." : server.Address.Split('.')[0], false, server.RestrictedAdmin);

            default:
                return new(account.UserName, "", false, false);
        }
    }

    /// <summary>Accepts user, DOMAIN\user and user@domain.</summary>
    private static (string User, string Domain) Split(string user, string domain)
    {
        var slash = user.IndexOf('\\');
        if (slash > 0) return (user[(slash + 1)..], user[..slash]);
        return user.Contains('@') ? (user, "") : (user, domain);
    }

    public static void Validate(Server server)
    {
        if (string.IsNullOrWhiteSpace(server.Name)) throw new RuleException("Enter a name.");
        if (Uri.CheckHostName(server.Address) == UriHostNameType.Unknown)
            throw new RuleException("Enter a server name or IP address, without a port.");
        if (server.Port is < 0 or > 65535) throw new RuleException("The port must be between 1 and 65535.");
    }

    public static void Validate(Account account)
    {
        if (string.IsNullOrWhiteSpace(account.Name)) throw new RuleException("Enter a name.");
        if (string.IsNullOrWhiteSpace(account.UserName)) throw new RuleException("Enter a user name.");
        if (account.Type == AccountType.EntraId && !account.UserName.Contains('@'))
            throw new RuleException("An Entra ID account must be written as user@domain.com.");
    }

    /// <summary>
    /// Compares the SSH host key with the saved one. Returns true when it is known,
    /// false when the user must check a new key. A changed key is always refused.
    /// </summary>
    public static bool IsKnownHostKey(Server server, string fingerprint)
    {
        if (string.IsNullOrEmpty(server.HostKey)) return false;
        if (server.HostKey == fingerprint) return true;
        throw new RuleException(
            $"{server.Name} shows another host key than last time. The connection was stopped before signing in. " +
            "If the server was reinstalled, clear the saved key under Properties.");
    }
}
