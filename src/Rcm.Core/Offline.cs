using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rcm.Core;

/// <summary>
/// The encrypted copy for "Work offline". It is off until the user turns it on, and only the Keeper master password opens it.
/// RCM is mostly unlocked with Windows Hello and then doesn't have that password. So a sync encrypts with a public key,
/// and the master password protects the private one. Neither the password nor the private key is kept in RCM.
/// </summary>
/// <param name="path">Null keeps the copy in memory, for demo mode and tests.</param>
/// <param name="protect">Ties the file to the Windows user, on top of the encryption here.</param>
public sealed class OfflineCopy(string? path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private const int Rounds = 1_000_000;

    private sealed record State(string Email, string Server, double? PasswordChanged, byte[] PublicKey, byte[] PrivateKey, DateTime SavedAt = default, Sealed? Copy = null);
    private sealed record Sealed(byte[] Key, byte[] Nonce, byte[] Tag, byte[] Data);
    private sealed record Contents(VaultSnapshot Vault, Dictionary<string, Login> Logins);
    private sealed record Login(string? Password, string? PrivateKey);

    private State? _state = Read(path, unprotect);

    public string? Email => _state?.Email;
    public DateTime SavedAt => _state?.SavedAt ?? default;
    public bool IsOnFor(IVaultStore store) => _state is { } s && s.Email.Equals(store.SignedInAs, StringComparison.OrdinalIgnoreCase) && s.Server == store.DataCentre;

    /// <summary>A copy from the future means that the clock was turned back, so it can't be trusted to end.</summary>
    public bool CanOpen(DateTime now) => _state is { Copy: not null } s && now - s.SavedAt < Lifetime && s.SavedAt - now < TimeSpan.FromMinutes(10);

    /// <summary>Removes the servers and passwords when they are too old. Work offline stays on, and the next sync makes a new copy.</summary>
    public void DropExpired(DateTime now)
    {
        if (_state is { Copy: not null } state && !CanOpen(now)) Write(state with { Copy = null });
    }

    /// <summary>After a sign-in: follows Keeper. Returns why the copy was deleted, or null.</summary>
    public string? Follow(IVaultStore store)
    {
        if (!IsOnFor(store)) return null;
        var reason = !store.AllowsOffline ? "Your company's Keeper settings don't allow offline use."
            : _state!.PasswordChanged != store.PasswordChanged ? "Your Keeper master password was changed. Turn on Work offline again to use the new one." : null;
        if (reason is not null) TurnOff();
        return reason;
    }

    public async Task TurnOnAsync(IVaultStore store, string masterPassword)
    {
        if (!store.AllowsOffline) throw new RuleException("Your company's Keeper settings don't allow offline use.");
        if (masterPassword == "" || !store.IsMasterPassword(masterPassword)) throw new RuleException("That isn't your Keeper master password.");
        var state = await Task.Run(() =>
        {
            using var keys = RSA.Create(3072);
            var guard = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA512, Rounds);
            return new State(store.SignedInAs, store.DataCentre, store.PasswordChanged, keys.ExportSubjectPublicKeyInfo(), keys.ExportEncryptedPkcs8PrivateKey(masterPassword, guard));
        });
        Write(state);
    }

    public void TurnOff()
    {
        if (path is not null) File.Delete(path);
        _state = null;
    }

    /// <summary>Replaces the copy with what was just read from Keeper. Does nothing when Work offline is off for this user.</summary>
    public async Task SaveAsync(IVaultStore store, VaultSnapshot vault, DateTime now)
    {
        if (!IsOnFor(store) || store is OfflineStore) return;
        var state = _state!;
        var logins = new Dictionary<string, Login>();
        foreach (var account in vault.Accounts) { var secret = await store.GetSecretAsync(account.Id); logins[account.Id] = new(secret.Password, secret.PrivateKey); }
        var next = await Task.Run(() =>
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(new Contents(vault, logins));
            var key = RandomNumberGenerator.GetBytes(32);
            try
            {
                using var keys = RSA.Create();
                keys.ImportSubjectPublicKeyInfo(state.PublicKey, out _);
                var (nonce, tag, hidden) = (RandomNumberGenerator.GetBytes(12), new byte[16], new byte[data.Length]);
                using var aes = new AesGcm(key, tag.Length);
                aes.Encrypt(nonce, data, hidden, tag, Bound(state with { SavedAt = now }));
                return state with { SavedAt = now, Copy = new(keys.Encrypt(key, RSAEncryptionPadding.OaepSHA256), nonce, tag, hidden) };
            }
            finally { CryptographicOperations.ZeroMemory(data); CryptographicOperations.ZeroMemory(key); }
        });
        // It may have been turned off, or on again, in the meantime.
        if (ReferenceEquals(state, _state)) Write(next);
    }

    public OfflineStore Open(string masterPassword, DateTime now)
    {
        if (!CanOpen(now)) throw new RuleException("The copy is too old. Sign in to Keeper to get a new one.");
        var state = _state!;
        if (Unlock(state, masterPassword) is not { } keys) throw new RuleException("That isn't the master password of this copy.");
        using (keys)
        {
            byte[] key = [], data = new byte[state.Copy!.Data.Length];
            try
            {
                key = keys.Decrypt(state.Copy.Key, RSAEncryptionPadding.OaepSHA256);
                using var aes = new AesGcm(key, state.Copy.Tag.Length);
                aes.Decrypt(state.Copy.Nonce, state.Copy.Data, state.Copy.Tag, data, Bound(state));
                var contents = JsonSerializer.Deserialize<Contents>(data)!;
                return new OfflineStore(state.Email, state.Server, state.SavedAt, contents.Vault,
                    contents.Logins.ToDictionary(l => l.Key, l => new Secret(l.Value.Password, l.Value.PrivateKey)), p => { using var right = Unlock(state, p); return right is not null; });
            }
            catch (Exception e) when (e is CryptographicException or JsonException) { throw new RuleException("The copy is damaged or was changed. Sign in to Keeper to get a new one."); }
            finally { CryptographicOperations.ZeroMemory(data); CryptographicOperations.ZeroMemory(key); }
        }
    }

    private static RSA? Unlock(State state, string masterPassword)
    {
        var keys = RSA.Create();
        try { keys.ImportEncryptedPkcs8PrivateKey(masterPassword, state.PrivateKey, out _); return keys; }
        catch (CryptographicException) { keys.Dispose(); return null; }
    }

    /// <summary>Readable, but it can't be changed without the copy being refused. So its age can't be made younger.</summary>
    private static byte[] Bound(State s) => Encoding.UTF8.GetBytes($"RCM offline 1|{s.Email}|{s.Server}|{s.SavedAt.Ticks}");

    private void Write(State state)
    {
        if (path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path + ".new", protect(JsonSerializer.SerializeToUtf8Bytes(state)));
            File.Move(path + ".new", path, true);
        }
        _state = state;
    }

    private static State? Read(string? path, Func<byte[], byte[]> unprotect)
    {
        try { return path is not null && File.Exists(path) ? JsonSerializer.Deserialize<State>(unprotect(File.ReadAllBytes(path))) : null; }
        // Another Windows user's file, or a damaged one. It can't be opened, and turning it on again replaces it.
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>The copy while it is open. It can be used to connect, and nothing in it can be changed.</summary>
public sealed partial class OfflineStore(string email, string server, DateTime savedAt, VaultSnapshot vault, IReadOnlyDictionary<string, Secret> secrets, Func<string, bool> isMasterPassword) : IVaultStore
{
    public DateTime SavedAt => savedAt;
    public string SignedInAs => email;
    public string DataCentre => server;
    public IReadOnlyList<string> PassedSteps => ["Master password, checked on this PC"];
    public bool AllowsOffline => true;
    public double? PasswordChanged => null;
    public Task<bool> IsReachableAsync() => Task.FromResult(false);
    public Task<VaultSnapshot> LoadAsync(bool full = false) => Task.FromResult(vault);
    public bool IsMasterPassword(string password) => isMasterPassword(password);
    public Task<Secret> GetSecretAsync(string accountId) => Task.FromResult(secrets.GetValueOrDefault(accountId) ?? new Secret(null));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static RuleException ReadOnly() => new("You are working offline, so nothing can be changed. Choose Sync, then Go online.");
    public Task<Customer> CreateCustomerAsync(string name) => throw ReadOnly();
    public Task ArrangeAsync(Customer customer) => throw ReadOnly();
    public Task<Folder> CreateFolderAsync(string customerId, string? parentId, string name) => throw ReadOnly();
    public Task<Folder> CreateTier0FolderAsync(Customer customer) => throw ReadOnly();
    public Task KeepForMyselfAsync(Account account) => throw ReadOnly();
    public Task RenameFolderAsync(Folder folder, string name) => throw ReadOnly();
    public Task MoveFolderAsync(Folder folder, string? parentId) => throw ReadOnly();
    public Task SetFolderDefaultAsync(Folder folder, string? accountId) => throw ReadOnly();
    public Task MoveServerAsync(Server moved, string? folderId) => throw ReadOnly();
    public Task<Server> SaveServerAsync(Server changed) => throw ReadOnly();
    public Task<int> AddServersAsync(IReadOnlyList<Server> servers) => throw ReadOnly();
    public Task<Account> SaveAccountAsync(Account account, Secret? secret) => throw ReadOnly();
    public Task DeleteServerAsync(string serverId) => throw ReadOnly();
    public Task DeleteAccountAsync(string accountId) => throw ReadOnly();
}
