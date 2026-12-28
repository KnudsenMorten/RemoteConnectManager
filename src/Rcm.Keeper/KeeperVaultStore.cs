using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KeeperSecurity.Authentication;
using KeeperSecurity.Authentication.Sync;
using KeeperSecurity.Commands;
using KeeperSecurity.Vault;
using Rcm.Core;

namespace Rcm.Keeper
{
    using Account = Rcm.Core.Account;
    using Folder = Rcm.Core.Folder;
    using Team = Rcm.Core.Team;

    /// <summary>
    /// A customer is an ordinary folder with a shared folder for each tier, see TierLayout. Servers and accounts are
    /// ordinary Keeper records, with RCM's own settings in custom fields, so they can also be read and corrected in Keeper.
    /// Earlier versions joined the tiers with a record in each. Those are still read, until ArrangeAsync removes them.
    /// </summary>
    public sealed partial class KeeperVaultStore : IVaultStore
    {
        private const string ServerType = "serverCredentials", LoginType = "login", SshKeyType = "sshKeys";
        private const string EnvironmentsFolder = "ENVIRONMENTS", Tier0Link = "RCM tier 0 folder", MainLink = "RCM main folder", FolderDefault = "RCM folder default account", DefaultFor = "RCM default for folders";
        private const string OwnFolder = "RCM - My logins", OwnEnvironment = "RCM environment", MyDefault = "RCM my default";
        private readonly AuthSync _auth;
        private readonly VaultOnline _vault;

        public KeeperVaultStore(AuthSync auth, string email, IReadOnlyList<string> passedSteps)
        {
            _auth = auth;
            _vault = new VaultOnline(auth);
            SignedInAs = email;
            PassedSteps = passedSteps;
        }

        public string SignedInAs { get; }
        public IReadOnlyList<string> PassedSteps { get; }
        public string DataCentre => _auth.Endpoint.Server;

        private static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

        public async Task<bool> IsReachableAsync()
        {
            // The same address as Keeper's library uses. Nothing about the user is sent.
            try { using var answer = await Http.GetAsync($"https://{DataCentre}/api/rest/ping"); return answer.IsSuccessStatusCode; }
            catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException) { return false; }
        }

        /// <summary>Tries the password on the encrypted key that came with the sign-in.</summary>
        public bool IsMasterPassword(string password) => _auth.AuthContext.CheckPasswordValid(password);

        /// <summary>The rule "restrict_offline_access" of the user's role. Anything but a clear no counts as a block.</summary>
        public bool AllowsOffline => _auth.AuthContext.Enforcements is not { } rules || !rules.TryGetValue("restrict_offline_access", out var rule) || rule is false;
        public double? PasswordChanged => _auth.AuthContext.Settings?.MasterPasswordLastModified;

        public async Task<VaultSnapshot> LoadAsync(bool full = false)
        {
            await _vault.SyncDown(full);
            var tiers = Tiers();
            var customers = new Dictionary<string, Customer>();
            var folders = new List<Folder>();
            foreach (var shared in _vault.SharedFolders)
            {
                if (!tiers.TryGetValue(shared.Uid, out var tier)) { customers[shared.Uid] = new Customer(shared.Uid, shared.Name); continue; }
                customers.TryAdd(tier.CustomerId, new Customer(tier.CustomerId, tier.CustomerName));
                folders.Add(new Folder(shared.Uid, tier.CustomerId, null, tier.IsTier0 ? Environments.Tier0Folder : Environments.Tier1Folder, tier.IsTier0));
            }
            var servers = new List<Server>();
            var accounts = new List<Account>();
            var defaults = new Dictionary<(string Customer, string Folder), string>();
            foreach (var node in _vault.Folders)
            {
                if (node.FolderType == FolderType.UserFolder || SharedOf(node) is not { } shared || !_vault.TryGetSharedFolder(shared, out var access)) continue;
                var alone = access.UsersPermissions.All(p => p.UserType == UserType.User && string.Equals(p.Name, SignedInAs, StringComparison.OrdinalIgnoreCase));
                var top = tiers.TryGetValue(shared, out var tier) ? shared : null;
                var customer = tier?.CustomerId ?? shared;
                var folder = top;
                if (node.FolderType == FolderType.SharedFolderFolder)
                {
                    folder = node.FolderUid;
                    folders.Add(new Folder(folder, customer, string.IsNullOrEmpty(node.ParentUid) || node.ParentUid == shared ? top : node.ParentUid, node.Name));
                }
                foreach (var uid in node.Records)
                {
                    if (!_vault.TryGetKeeperRecord(uid, out var found) || found is not TypedRecord record) continue;
                    if (record.TypeName == ServerType) servers.Add(ToServer(record, customer, folder));
                    else if (record.TypeName is LoginType or SshKeyType && ToAccount(record, customer, folder) is { } account)
                    {
                        accounts.Add(account with { OnlyIHaveIt = alone && record.Owner });
                        foreach (var id in DefaultsOf(record)) defaults[(customer, id)] = record.Uid;
                    }
                }
            }
            // Last, so the user's own choice for a folder goes before a shared one.
            foreach (var record in OwnRecords())
                if (Get(record, OwnEnvironment) is { } customer && customers.ContainsKey(customer) && ToAccount(record, customer, null) is { } account)
                {
                    accounts.Add(account with { IsOwn = true, IsShared = record.Shared, IsMyDefault = Get(record, MyDefault) == "yes" });
                    foreach (var id in DefaultsOf(record)) defaults[(customer, id)] = record.Uid;
                }
            // Accounts the user was given. Anybody can share a record, so what it says about defaults is never used: RCM
            // takes one by itself only when the server points to it.
            var inFolders = _vault.Folders.Where(f => f.FolderType != FolderType.UserFolder).SelectMany(f => f.Records).ToHashSet();
            foreach (var record in _vault.KeeperRecords.OfType<TypedRecord>().Where(r => !r.Owner && r.TypeName is LoginType or SshKeyType && !inFolders.Contains(r.Uid)))
                if (Get(record, OwnEnvironment) is { } customer && customers.ContainsKey(customer) && ToAccount(record, customer, null) is { } account)
                    accounts.Add(account with { IsDelegated = true });
            folders = folders.Select(f => f with { DefaultAccountId = defaults.GetValueOrDefault((f.CustomerId, f.Id)) ?? Links(f.Id, FolderDefault).FirstOrDefault() }).ToList();
            return new VaultSnapshot(customers.Values.ToList(), folders, servers, accounts);
        }

        public Task<Secret> GetSecretAsync(string accountId)
        {
            var record = Find(accountId);
            var key = record.Fields.OfType<TypedField<FieldTypeKeyPair>>().FirstOrDefault()?.Values.FirstOrDefault()?.PrivateKey;
            return Task.FromResult(new Secret(Value(record, "password"), string.IsNullOrEmpty(key) ? null : key));
        }

        public async Task<Customer> CreateCustomerAsync(string name) =>
            new(await CreateSharedAsync(TierLayout.Tier1Name(name), await GroupAsync(name)), name);

        public async Task<Folder> CreateTier0FolderAsync(Customer customer)
        {
            if (!Tiers().ContainsKey(customer.Id)) await ArrangeAsync(customer);
            var group = Node(customer.Id).ParentUid;
            if (string.IsNullOrEmpty(group))
            {
                group = await GroupAsync(customer.Name);
                await SendMoveAsync(customer.Id, group);
            }
            var name = TierLayout.Tier0Name(customer.Name);
            var uid = _vault.SharedFolders.FirstOrDefault(f => f.Name == name && Node(f.Uid).ParentUid == group)?.Uid ?? await CreateSharedAsync(name, group);
            return new Folder(uid, customer.Id, null, Environments.Tier0Folder, true);
        }

        /// <summary>
        /// Every step can be repeated, so it can be run again when it was interrupted. The records that joined the
        /// tiers before are deleted last, when the folders do the same.
        /// </summary>
        public async Task ArrangeAsync(Customer customer)
        {
            await _vault.SyncDown();
            var main = customer.Id;
            var tier0 = Tiers().Where(t => t.Value.CustomerId == main && t.Value.IsTier0).Select(t => t.Key).FirstOrDefault();
            var name = TierLayout.CustomerName(Node(main).Name);
            if (Node(main).Name != TierLayout.Tier1Name(name)) await _vault.RenameFolder(main, TierLayout.Tier1Name(name));
            if (tier0 != null && Node(tier0).Name != TierLayout.Tier0Name(name)) await _vault.RenameFolder(tier0, TierLayout.Tier0Name(name));

            var group = await GroupAsync(name);
            foreach (var uid in new[] { main, tier0 })
                if (uid != null && Node(uid).ParentUid != group) await SendMoveAsync(uid, group);

            // Tier 1 was a folder inside the customer. Now the shared folder itself is Tier 1.
            if (Node(main).Subfolders.Select(Node).FirstOrDefault(f => Same(f.Name, Environments.Tier1Folder)) is { } inner)
            {
                var taken = Node(main).Subfolders.Select(uid => Node(uid).Name).ToList();
                if (inner.Subfolders.Select(uid => Node(uid).Name).FirstOrDefault(n => taken.Any(t => Same(t, n))) is { } twice)
                    throw new RuleException($"There are two folders called {twice}. Rename one of them, then try again.");
                var uid = inner.FolderUid;
                foreach (var sub in inner.Subfolders.ToArray()) await SendMoveAsync(sub, main);
                await MoveRecordsAsync(uid, main);
                await DeleteEmptyAsync(uid);
            }

            await _vault.SyncDown();
            if (Node(main).ParentUid != group || (tier0 != null && !(Tiers().TryGetValue(tier0, out var place) && place.CustomerId == main && Node(tier0).ParentUid == group)))
                throw new RuleException("Keeper hasn't moved the folders yet. Choose Sync, then try again. Nothing is lost.");
            foreach (var folder in _vault.Folders.Where(f => f.FolderType != FolderType.UserFolder && (SharedOf(f) == main || SharedOf(f) == tier0)).Select(f => f.FolderUid).ToList())
            {
                if (Links(folder, FolderDefault).FirstOrDefault() is { } account) await SetDefaultAsync(folder, account, main);
                await DeleteSettingsAsync(folder, FolderDefault, Tier0Link, MainLink);
            }
        }

        public async Task KeepForMyselfAsync(Account account)
        {
            var record = Find(account.Id);
            if (!record.Owner) throw new RuleException("somebody else owns this account in Keeper, so only they can make it personal.");
            var own = await OwnFolderAsync();
            Set(record, OwnEnvironment, account.CustomerId);
            await _vault.UpdateRecord(record);
            await _vault.MoveRecords([new RecordPath { RecordUid = account.Id, FolderUid = account.FolderId ?? account.CustomerId }], own);
            await _vault.SyncDown();
            if (!Node(own).Records.Contains(account.Id) || _vault.Folders.Any(f => f.FolderType != FolderType.UserFolder && f.Records.Contains(account.Id)))
                throw new RuleException($"Keeper hasn't moved {account.Name} to your own vault, so others may still have it. Look at it in Keeper.");
        }

        /// <summary>Only an ordinary folder at the top of the user's own vault counts. Nobody else can put a login there.</summary>
        private FolderNode FindOwnFolder() =>
            _vault.Folders.FirstOrDefault(f => f.FolderType == FolderType.UserFolder && string.IsNullOrEmpty(f.ParentUid) && !string.IsNullOrEmpty(f.FolderUid) && f.Name == OwnFolder);

        private async Task<string> OwnFolderAsync() => (FindOwnFolder() ?? await _vault.CreateFolder(OwnFolder, null)).FolderUid;

        private List<TypedRecord> OwnRecords() => FindOwnFolder() is not { } own ? []
            : own.Records.Select(uid => _vault.TryGetKeeperRecord(uid, out var r) ? r as TypedRecord : null).Where(r => r?.TypeName is LoginType or SshKeyType && r.Owner).ToList();

        /// <summary>The customer's folder in ENVIRONMENTS. An ordinary folder in the user's own vault, which nobody else sees.</summary>
        private async Task<string> GroupAsync(string customer)
        {
            async Task<string> OwnAsync(string name, string parent) =>
                (_vault.Folders.FirstOrDefault(f => f.FolderType == FolderType.UserFolder && (f.ParentUid ?? "") == (parent ?? "") && Same(f.Name, name))
                    ?? await _vault.CreateFolder(name, parent)).FolderUid;
            return await OwnAsync(customer, await OwnAsync(EnvironmentsFolder, null));
        }

        // Nobody else gets access. The options only set what future members may do.
        private async Task<string> CreateSharedAsync(string name, string group) =>
            (await _vault.CreateFolder(name, group, new SharedFolderOptions { CanEdit = false, CanShare = false, ManageRecords = false, ManageUsers = false })).FolderUid;

        /// <summary>
        /// The shared folders that are a tier. In the earlier layout both must point to each other. Otherwise someone
        /// could share a folder that claims to belong to a customer, and have its accounts used on their own servers.
        /// </summary>
        private Dictionary<string, TierPlace> Tiers()
        {
            var shared = _vault.SharedFolders.ToList();
            var found = TierLayout.Read(shared.Select(f => new SharedPlace(f.Uid, f.Name, _vault.TryGetFolder(f.Uid, out var node) && !string.IsNullOrEmpty(node.ParentUid) ? node.ParentUid : null)).ToList())
                .ToDictionary(t => t.Key, t => t.Value);
            foreach (var main in shared.Where(f => !found.TryGetValue(f.Uid, out var tier) || !tier.IsTier0))
                foreach (var uid in Links(main.Uid, Tier0Link).Where(t => t != main.Uid && shared.Any(f => f.Uid == t) && Links(t, MainLink).Contains(main.Uid) && Links(t, Tier0Link).Count == 0))
                    found[uid] = new TierPlace(main.Uid, TierLayout.CustomerName(main.Name), true);
            return found;
        }

        private List<string> Links(string folder, string label) =>
            !_vault.TryGetFolder(folder, out var node) ? [] : node.Records
                .Select(uid => _vault.TryGetKeeperRecord(uid, out var r) && r is TypedRecord typed ? Get(typed, label) : null)
                .Where(uid => uid != null).ToList();

        public async Task<Folder> CreateFolderAsync(string customerId, string parentId, string name)
        {
            var node = await _vault.CreateFolder(name, parentId ?? customerId);
            return new Folder(node.FolderUid, customerId, parentId, name);
        }

        public Task RenameFolderAsync(Folder folder, string name) => _vault.RenameFolder(folder.Id, name);

        public async Task SetFolderDefaultAsync(Folder folder, string accountId)
        {
            await SetDefaultAsync(folder.Id, accountId, folder.CustomerId);
            await DeleteSettingsAsync(folder.Id, FolderDefault);
        }

        /// <summary>Stored on the account, so nothing extra shows up in a folder that is shared.</summary>
        private async Task SetDefaultAsync(string folder, string accountId, string customer)
        {
            var own = OwnRecords();
            // An own login is only this user's default, so the shared default stays for everybody else.
            var others = accountId != null && own.Any(r => r.Uid == accountId) ? own : own.Concat(RecordsOf(customer));
            foreach (var record in others.Where(r => r.Uid != accountId && DefaultsOf(r).Contains(folder)).ToList())
                await StoreDefaultsAsync(record, DefaultsOf(record).Where(id => id != folder));
            if (accountId != null && Find(accountId) is var account && !DefaultsOf(account).Contains(folder))
                await StoreDefaultsAsync(account, DefaultsOf(account).Append(folder));
        }

        private async Task StoreDefaultsAsync(TypedRecord record, IEnumerable<string> folders)
        {
            Set(record, DefaultFor, string.Join(" ", folders));
            await _vault.UpdateRecord(record);
        }

        private static string[] DefaultsOf(TypedRecord record) => Get(record, DefaultFor)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

        private IEnumerable<TypedRecord> RecordsOf(string customer)
        {
            var tiers = Tiers();
            return _vault.Folders.Where(f => f.FolderType != FolderType.UserFolder && SharedOf(f) is { } shared && (tiers.TryGetValue(shared, out var tier) ? tier.CustomerId : shared) == customer)
                .SelectMany(f => f.Records).Distinct().Select(uid => _vault.TryGetKeeperRecord(uid, out var r) ? r as TypedRecord : null).Where(r => r != null);
        }

        private async Task DeleteSettingsAsync(string folder, params string[] labels)
        {
            var old = Node(folder).Records.Where(uid => _vault.TryGetKeeperRecord(uid, out var r) && r is TypedRecord typed && labels.Any(l => Get(typed, l) != null))
                .Select(uid => new RecordPath { RecordUid = uid, FolderUid = folder }).ToArray();
            if (old.Length > 0) await _vault.DeleteRecords(old);
        }
        public Task MoveServerAsync(Server server, string folderId) =>
            _vault.MoveRecords([new RecordPath { RecordUid = server.Id, FolderUid = server.FolderId ?? server.CustomerId }], folderId ?? server.CustomerId);

        public async Task MoveFolderAsync(Folder folder, string parentId)
        {
            var parent = parentId ?? folder.CustomerId;
            if (SharedOf(Node(folder.Id)) == SharedOf(Node(parent))) { await SendMoveAsync(folder.Id, parent); return; }
            try { await MoveContentAsync(folder.Id, parent, folder.CustomerId); }
            catch (Exception e) { throw new RuleException($"{folder.Name} wasn't moved completely. Nothing is lost: the rest is still in the old folder.\n\n{e.Message}"); }
        }

        /// <summary>
        /// Between two shared folders, Keeper's library doesn't prepare the keys of the records in a folder. So the folder
        /// is made again and its records are moved. The old folder is deleted only when Keeper says it is empty.
        /// </summary>
        private async Task MoveContentAsync(string source, string parent, string customer)
        {
            var target = (await _vault.CreateFolder(Node(source).Name, parent)).FolderUid;
            await MoveRecordsAsync(source, target);
            foreach (var sub in Node(source).Subfolders.ToArray()) await MoveContentAsync(sub, target, customer);
            if (RecordsOf(customer).FirstOrDefault(r => DefaultsOf(r).Contains(source)) is { } account) await SetDefaultAsync(target, account.Uid, customer);
            await DeleteEmptyAsync(source);
        }

        /// <summary>
        /// Moves a folder inside one shared folder, or a shared folder in the user's own vault. Keeper needs to know the
        /// folder it comes from. The library sends the folder itself there, so the request is made here.
        /// </summary>
        private async Task SendMoveAsync(string uid, string target)
        {
            var (node, to) = (Node(uid), Node(target));
            var from = string.IsNullOrEmpty(node.ParentUid) ? null : Node(node.ParentUid);
            await _auth.ExecuteAuthCommand(new MoveCommand
            {
                toUid = to.FolderUid, toType = TypeText(to.FolderType), isLink = false,
                moveObjects = [new MoveObject { uid = uid, type = TypeText(node.FolderType), cascade = true, fromUid = from?.FolderUid, fromType = TypeText(from?.FolderType ?? FolderType.UserFolder) }],
            });
            await _vault.SyncDown();
        }

        private static string TypeText(FolderType type) => type switch
        {
            FolderType.SharedFolder => "shared_folder", FolderType.SharedFolderFolder => "shared_folder_folder", _ => "user_folder",
        };

        private async Task MoveRecordsAsync(string source, string target)
        {
            var records = Node(source).Records.Select(uid => new RecordPath { RecordUid = uid, FolderUid = source }).ToArray();
            if (records.Any(r => !_vault.TryGetKeeperRecord(r.RecordUid, out _))) throw new RuleException($"{Node(source).Name} has records that RCM can't read.");
            if (records.Length > 0) await _vault.MoveRecords(records, target);
        }

        private async Task DeleteEmptyAsync(string uid)
        {
            await _vault.SyncDown();
            var left = Node(uid);
            if (left.Records.Count > 0 || left.Subfolders.Count > 0) throw new RuleException($"{left.Name} still has content, so it was kept.");
            await _vault.DeleteFolder(uid);
        }

        private FolderNode Node(string uid) =>
            _vault.TryGetFolder(uid, out var node) ? node : throw new RuleException("The folder no longer exists in Keeper. Choose Sync.");

        private static string SharedOf(FolderNode node) => node.FolderType == FolderType.SharedFolder ? node.FolderUid : node.SharedFolderUid;

        private static bool Same(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        public async Task<Server> SaveServerAsync(Server server)
        {
            var record = ToRecord(server);
            return server with { Id = await StoreAsync(record, server.Id, server.FolderId ?? server.CustomerId) };
        }

        public async Task<int> AddServersAsync(IReadOnlyList<Server> servers)
        {
            // The batch only knows folders that have been read from Keeper.
            await _vault.SyncDown();
            var batch = new BatchVaultOperations(_vault, RecordMatch.None);
            foreach (var server in servers)
                if (!batch.AddRecord(ToRecord(server), Node(server.FolderId ?? server.CustomerId))) throw new RuleException($"{server.Name} couldn't be prepared for Keeper.");
            var result = await batch.ApplyChanges();
            await _vault.SyncDown();
            return result.TypedRecordCount;
        }

        private TypedRecord ToRecord(Server server)
        {
            var record = server.Id == "" ? New(ServerType) : Find(server.Id);
            record.Title = server.Name;
            var host = Field<FieldTypeHost>(record, "host");
            host.HostName = server.Address;
            host.Port = server.Port > 0 ? server.Port.ToString() : "";
            Set(record, "RCM protocol", server.Protocol.ToString());
            Set(record, "RCM default account", server.DefaultAccountId);
            Set(record, "RCM clipboard", server.AllowClipboard ? "yes" : "no");
            Set(record, "RCM drives", server.AllowDrives ? "yes" : "no");
            Set(record, "RCM restricted admin", server.RestrictedAdmin ? "yes" : "no");
            Set(record, "RCM host key", server.HostKey);
            return record;
        }

        public async Task<Account> SaveAccountAsync(Account account, Secret secret)
        {
            var record = account.Id == "" ? New(account.Type == AccountType.SshKey ? SshKeyType : LoginType) : Find(account.Id);
            if (record.TypeName == SshKeyType != (account.Type == AccountType.SshKey))
                throw new RuleException("An SSH key account can't be changed to another type. Create a new account instead.");
            record.Title = account.Name;
            SetValue(record, "login", account.UserName);
            Set(record, "RCM type", account.Type.ToString());
            Set(record, "RCM domain", account.Domain);
            Set(record, "RCM confirm each use", account.ConfirmEachUse ? "yes" : "no");
            if (secret != null)
            {
                SetValue(record, "password", secret.Password);
                if (account.Type == AccountType.SshKey && !string.IsNullOrEmpty(secret.PrivateKey))
                    Field<FieldTypeKeyPair>(record, "keyPair").PrivateKey = secret.PrivateKey;
            }
            if (account.IsOwn)
            {
                Set(record, OwnEnvironment, account.CustomerId);
                Set(record, MyDefault, account.IsMyDefault ? "yes" : "no");
                return account with { FolderId = null, Id = await StoreAsync(record, account.Id, account.Id == "" ? await OwnFolderAsync() : null) };
            }
            return account with { Id = await StoreAsync(record, account.Id, account.FolderId ?? account.CustomerId) };
        }

        public Task DeleteServerAsync(string serverId) => DeleteAsync(serverId);
        public Task DeleteAccountAsync(string accountId) => DeleteAsync(accountId);

        public async ValueTask DisposeAsync()
        {
            _vault.Dispose();
            try { await _auth.Logout(); }
            catch (Exception) { /* Without a connection the session ends by itself. */ }
            _auth.Dispose();
        }

        private static Server ToServer(TypedRecord record, string customer, string folder)
        {
            var host = record.Fields.OfType<TypedField<FieldTypeHost>>().FirstOrDefault()?.Values.FirstOrDefault();
            return new Server
            {
                Id = record.Uid, CustomerId = customer, FolderId = folder, Name = record.Title ?? "",
                Address = host?.HostName ?? "",
                Port = int.TryParse(host?.Port, out var port) ? port : 0,
                Protocol = Enum.TryParse<Protocol>(Get(record, "RCM protocol"), out var protocol) ? protocol : Protocol.Rdp,
                DefaultAccountId = Get(record, "RCM default account"),
                AllowClipboard = Get(record, "RCM clipboard") == "yes",
                AllowDrives = Get(record, "RCM drives") == "yes",
                RestrictedAdmin = Get(record, "RCM restricted admin") == "yes",
                HostKey = Get(record, "RCM host key"),
            };
        }

        private static Account ToAccount(TypedRecord record, string customer, string folder)
        {
            if (Get(record, Tier0Link) != null || Get(record, MainLink) != null || Get(record, FolderDefault) != null) return null;
            var known = Enum.TryParse<AccountType>(Get(record, "RCM type"), out var type);
            // Logins for websites can also live in the customer's folder. They aren't server accounts.
            if (!known && record.TypeName == LoginType && !string.IsNullOrEmpty(Value(record, "url"))) return null;
            if (!known) type = record.TypeName == SshKeyType ? AccountType.SshKey : AccountType.ActiveDirectory;
            return new Account
            {
                Id = record.Uid, CustomerId = customer, FolderId = folder, Name = record.Title ?? "", Type = type,
                UserName = Value(record, "login") ?? "",
                Domain = Get(record, "RCM domain") ?? "",
                ConfirmEachUse = Get(record, "RCM confirm each use") == "yes",
            };
        }

        private TypedRecord New(string type)
        {
            if (!_vault.TryGetRecordTypeByName(type, out var definition))
                throw new RuleException($"Keeper's record type \"{type}\" isn't available in this vault.");
            var record = new TypedRecord(type);
            foreach (var field in definition.Fields) record.Fields.Add(field.CreateTypedField());
            return record;
        }

        private TypedRecord Find(string uid) =>
            _vault.TryGetKeeperRecord(uid, out var record) && record is TypedRecord typed ? typed
                : throw new RuleException("The record no longer exists in Keeper. Choose Sync.");

        private async Task<string> StoreAsync(TypedRecord record, string id, string folder) =>
            id == "" ? (await _vault.CreateRecord(record, folder)).Uid : (await _vault.UpdateRecord(record)).Uid;

        private Task DeleteAsync(string uid)
        {
            var folder = _vault.Folders.FirstOrDefault(f => f.Records.Contains(uid));
            return folder == null ? Task.CompletedTask : _vault.DeleteRecords([new RecordPath { RecordUid = uid, FolderUid = folder.FolderUid }]);
        }

        private static T Field<T>(TypedRecord record, string name)
        {
            var field = record.Fields.OfType<TypedField<T>>().FirstOrDefault(f => f.FieldName == name);
            if (field == null) record.Fields.Add(field = new TypedField<T>(name));
            return field.TypedValue;
        }

        private static string Value(TypedRecord record, string name) =>
            record.Fields.OfType<TypedField<string>>().FirstOrDefault(f => f.FieldName == name)?.Values.FirstOrDefault();

        private static void SetValue(TypedRecord record, string name, string value)
        {
            var field = record.Fields.OfType<TypedField<string>>().FirstOrDefault(f => f.FieldName == name);
            if (field == null) record.Fields.Add(field = new TypedField<string>(name));
            Replace(field, value);
        }

        private static string Get(TypedRecord record, string label)
        {
            var value = record.Custom.OfType<TypedField<string>>().FirstOrDefault(f => f.FieldLabel == label)?.Values.FirstOrDefault();
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static void Set(TypedRecord record, string label, string value)
        {
            var field = record.Custom.OfType<TypedField<string>>().FirstOrDefault(f => f.FieldLabel == label);
            if (field == null) record.Custom.Add(field = new TypedField<string>("text", label));
            Replace(field, value);
        }

        private static void Replace(TypedField<string> field, string value)
        {
            field.Values.Clear();
            if (!string.IsNullOrEmpty(value)) field.Values.Add(value);
        }
    }
}
