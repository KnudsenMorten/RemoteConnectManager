using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Rcm.Core;

public sealed record RocketServer(string Customer, IReadOnlyList<string> Path, string Name, string Address, int Port, Protocol Protocol);

public sealed record RocketAccount(string Customer, string Name, AccountType Type, string UserName, string Domain);

public sealed record RocketCustomer(string Name, IReadOnlyList<RocketServer> Servers, IReadOnlyList<RocketAccount> Accounts);

public sealed record RocketFile(IReadOnlyList<RocketCustomer> Customers, IReadOnlyList<string> Skipped);

/// <param name="Existing">The environment with the same name in RCM.</param>
/// <param name="RenamedTo">An environment with another name that holds most of the same servers.</param>
/// <param name="Servers">The servers that RCM doesn't have.</param>
public sealed record RocketState(RocketCustomer Customer, Customer? Existing, string? RenamedTo, IReadOnlyList<RocketServer> Servers, IReadOnlyList<RocketAccount> Accounts)
{
    public bool IsNew => Existing is null && RenamedTo is null;
    public bool IsComplete => !IsNew && Servers.Count + Accounts.Count == 0;
}

public sealed record ImportResult(int Servers, int Accounts, int AlreadyThere);

/// <summary>
/// Reads a Rocket Remote Desktop export (.rde) on this PC. Passwords are encrypted by Rocket
/// and are never read: imported accounts have to be given a password in RCM.
/// </summary>
public static class RocketImport
{
    public static RocketFile Read(Stream file)
    {
        var data = Load(file).Root?.Element("Data")?.Value;
        if (string.IsNullOrWhiteSpace(data) || !data.TrimStart().StartsWith('<'))
            throw new RuleException("This isn't a Rocket export that RCM can read. Export it from Rocket without a password.");

        var items = Load(new MemoryStream(Encoding.UTF8.GetBytes(WithoutDeclaration(data))))
            .Descendants("BaseItem")
            .Select(e => new Item(e))
            .Where(i => i.Id != "")
            .GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());

        var servers = new List<RocketServer>();
        var accounts = new List<RocketAccount>();
        var skipped = new List<string>();
        foreach (var item in items.Values)
        {
            var path = PathTo(item, items);
            var customer = path.Count > 1 ? path[1] : "Unsorted";
            if (item.Get("ConnectionProperties") is { } connection)
            {
                var address = Text(connection, "Destination");
                // Some connections have only a name for people there, and the real address in the other field.
                if (address == "" || (address.Contains(' ') && Text(connection, "IpAddress") != "")) address = Text(connection, "IpAddress");
                if (address == "") { skipped.Add($"{item.Name}: without an address"); continue; }

                Protocol protocol;
                switch (Text(connection, "Protocol").ToUpperInvariant())
                {
                    case "RDP": protocol = Protocol.Rdp; break;
                    case "SSH": protocol = Protocol.Ssh; break;
                    default: skipped.Add($"{item.Name}: {Text(connection, "Protocol")} (not supported)"); continue;
                }

                var port = protocol == Protocol.Rdp && int.TryParse(Text(item.Get("RDPConnectionProperties"), "Port"), out var p) ? p : 0;
                var colon = address.LastIndexOf(':');
                if (colon > 0 && address.IndexOf(':') == colon && int.TryParse(address[(colon + 1)..], out var inline))
                    (address, port) = (address[..colon], inline);
                if (port == (protocol == Protocol.Ssh ? 22 : 3389)) port = 0;
                if (Uri.CheckHostName(address) == UriHostNameType.Unknown) { skipped.Add($"{item.Name}: with an address that can't be used"); continue; }

                if (servers.Any(s => Key(s.Customer) == Key(customer) && Key(s.Name) == Key(item.Name) && Key(s.Address) == Key(address) && s.Port == port && s.Protocol == protocol))
                {
                    skipped.Add($"{item.Name}: listed twice");
                    continue;
                }
                servers.Add(new(customer, [.. path.Skip(2)], item.Name, address, port, protocol));
            }
            else if (item.Get("CredentialsSaveProperties") is { } credentials)
            {
                var user = Text(credentials, "Username");
                if (user == "") { skipped.Add($"{item.Name}: without a user name"); continue; }
                var local = Text(credentials, "UseLocalComputer").Equals("true", StringComparison.OrdinalIgnoreCase);
                accounts.Add(new(customer, item.Name, local ? AccountType.Local : AccountType.ActiveDirectory, user, local ? "" : Text(credentials, "Domain")));
            }
        }

        // Rocket keeps servers and accounts in two trees, so folders are matched by name.
        var names = servers.Select(s => s.Customer).Concat(accounts.Select(a => a.Customer))
            .GroupBy(Key).OrderBy(g => g.First(), StringComparer.CurrentCultureIgnoreCase);
        return new([.. names.Select(g => new RocketCustomer(g.First(),
            [.. servers.Where(s => Key(s.Customer) == g.Key)],
            [.. accounts.Where(a => Key(a.Customer) == g.Key)]))], skipped);
    }

    /// <summary>What RCM already has of each customer in the export. The same rules decide what an import adds.</summary>
    public static IReadOnlyList<RocketState> Compare(IEnumerable<RocketCustomer> customers, VaultSnapshot vault)
    {
        var all = customers.ToList();
        var names = all.Select(c => Key(c.Name)).ToHashSet();
        return [.. all.Select(source =>
        {
            var customer = vault.Customers.FirstOrDefault(c => Key(c.Name) == Key(source.Name));
            // An environment that was renamed in RCM is pointed out, never filled: it could belong to somebody else.
            var renamed = customer is not null || source.Servers.Count == 0 ? null : vault.Customers.FirstOrDefault(c => !names.Contains(Key(c.Name)) &&
                source.Servers.Count(s => vault.Servers.Any(v => v.CustomerId == c.Id && Key(v.Name) == Key(s.Name) && Key(v.Address) == Key(s.Address))) * 2 > source.Servers.Count);
            var id = (customer ?? renamed)?.Id;
            return new RocketState(source, customer, renamed?.Name,
                Missing(source.Servers, [.. vault.Servers.Where(s => s.CustomerId == id)],
                    (s => $"{Key(s.Name)}|{Key(s.Address)}|{s.Protocol}|{s.Port}", v => $"{Key(v.Name)}|{Key(v.Address)}|{v.Protocol}|{v.Port}"),
                    (s => Key(s.Name) + "|" + Key(s.Address), v => Key(v.Name) + "|" + Key(v.Address)),
                    (s => Key(s.Name), v => Key(v.Name)),
                    (s => $"{Key(s.Address)}|{s.Protocol}|{s.Port}", v => $"{Key(v.Address)}|{v.Protocol}|{v.Port}")),
                Missing(source.Accounts, [.. vault.Accounts.Where(a => a.CustomerId == id)],
                    (a => Key(a.Name), v => Key(v.Name)),
                    (a => $"{Key(a.Domain)}|{Key(a.UserName)}|{a.Type}", v => $"{Key(v.Domain)}|{Key(v.UserName)}|{v.Type}")));
        })];
    }

    /// <summary>
    /// Pairs each item with one that RCM has, the closest match first, so an item that got a new name or address
    /// in RCM isn't added again. One item in RCM never counts for two in the export.
    /// </summary>
    private static List<T> Missing<T, TKnown>(IReadOnlyList<T> source, List<TKnown> known, params (Func<T, string> Source, Func<TKnown, string> Known)[] keys)
    {
        var left = source.ToList();
        foreach (var key in keys)
            left = left.Where(item =>
            {
                var at = known.FindIndex(k => key.Known(k) == key.Source(item));
                if (at >= 0) known.RemoveAt(at);
                return at < 0;
            }).ToList();
        return left;
    }

    /// <summary>Makes an environment of each folder of a customer, for a Rocket folder that holds several customers.</summary>
    public static IReadOnlyList<RocketCustomer> Split(RocketCustomer source)
    {
        var parts = source.Servers.Where(s => s.Path.Count > 0).GroupBy(s => Key(s.Path[0]))
            .Select(g => new RocketCustomer(g.First().Path[0].Trim(), [.. g.Select(s => s with { Customer = g.First().Path[0].Trim(), Path = [.. s.Path.Skip(1)] })], [])).ToList();
        var top = source.Servers.Where(s => s.Path.Count == 0).ToList();
        return top.Count + source.Accounts.Count > 0 ? [source with { Servers = top }, .. parts] : parts;
    }

    /// <summary>Joins customers with the same name.</summary>
    public static IReadOnlyList<RocketCustomer> Join(IEnumerable<RocketCustomer> customers) =>
        [.. customers.GroupBy(c => Key(c.Name)).Select(g => new RocketCustomer(g.First().Name, [.. g.SelectMany(c => c.Servers)], [.. g.SelectMany(c => c.Accounts)]))];

    /// <summary>How much of the export is in RCM, and why the rest isn't.</summary>
    public static string Report(IReadOnlyList<RocketCustomer> customers, IReadOnlyList<string> skipped, VaultSnapshot vault, string source = "Rocket")
    {
        var states = Compare(customers, vault);
        int total = customers.Sum(c => c.Servers.Count), missing = states.Sum(s => s.Servers.Count);
        var text = $"{total - missing} of {total} servers from {source} are in RCM.";
        if (missing > 0) text += $" The other {missing} are in {states.Count(s => s.Servers.Count > 0)} environments that aren't complete.";
        if (skipped.Count > 0) text += $"\n\nLeft out, {skipped.Count}: " + string.Join(", ", skipped.GroupBy(s => s[(s.LastIndexOf(": ", StringComparison.Ordinal) + 2)..]).Select(g => $"{g.Count()} {g.Key}")) + ".";
        return text;
    }

    /// <summary>Adds what is missing of the chosen customers. Running it twice doesn't create duplicates.</summary>
    public static async Task<ImportResult> ImportAsync(IVaultStore store, IEnumerable<RocketCustomer> chosen, IProgress<string>? progress = null)
    {
        var vault = await store.LoadAsync();
        var states = Compare(chosen, vault);
        int servers = 0, accounts = 0, existing = states.Sum(s => s.Customer.Servers.Count + s.Customer.Accounts.Count - s.Servers.Count - s.Accounts.Count);
        var total = states.Sum(s => s.Servers.Count + s.Accounts.Count);
        try
        {
            foreach (var state in states)
            {
                // Under its own name, also when RCM seems to have it under another: the user chose it.
                var (missingServers, missingAccounts) = state.RenamedTo is null ? (state.Servers, state.Accounts) : (state.Customer.Servers, state.Customer.Accounts);
                if (state.Existing is not null && missingServers.Count + missingAccounts.Count == 0) continue;
                void Tell() => progress?.Report($"{state.Customer.Name}, {servers + accounts} of {total} done");
                Tell();
                var customer = state.Existing ?? await store.CreateCustomerAsync(state.Customer.Name);
                var folders = vault.Folders.Where(f => f.CustomerId == customer.Id).ToList();
                // Customers from before the tier folders have their folders at the top.
                var top = folders.Count == 0 || folders.Any(f => f.Id == customer.Id) ? customer.Id : null;
                foreach (var a in missingAccounts)
                {
                    await store.SaveAccountAsync(new Account { CustomerId = customer.Id, Name = a.Name, Type = a.Type, UserName = a.UserName, Domain = a.Domain, IsOwn = true }, null);
                    accounts++;
                    Tell();
                }
                var added = new List<Server>();
                foreach (var s in missingServers)
                {
                    var parent = top;
                    foreach (var name in s.Path)
                    {
                        var folder = folders.FirstOrDefault(f => f.ParentId == parent && Key(f.Name) == Key(name));
                        if (folder is null) folders.Add(folder = await store.CreateFolderAsync(customer.Id, parent, name));
                        parent = folder.Id;
                    }
                    added.Add(new Server { CustomerId = customer.Id, FolderId = parent, Name = s.Name, Address = s.Address, Port = s.Port, Protocol = s.Protocol });
                }
                foreach (var batch in added.Chunk(500))
                {
                    var saved = await store.AddServersAsync(batch);
                    servers += saved;
                    Tell();
                    if (saved < batch.Length) throw new RuleException($"Keeper refused {batch.Length - saved} servers.");
                }
            }
        }
        catch (Exception e) { throw new RuleException($"The import stopped: {e.Message}\n\n{servers} servers and {accounts} accounts were saved. Import again to continue. Nothing is added twice."); }
        return new(servers, accounts, existing);
    }

    private static string Key(string name) => name.Trim().ToUpperInvariant();
    private static string Text(XElement? parent, string name) => parent?.Element(name)?.Value.Trim() ?? "";

    /// <summary>Folder names from the root down to the item's own folder.</summary>
    private static List<string> PathTo(Item item, Dictionary<string, Item> items)
    {
        var path = new List<string>();
        var seen = new HashSet<string> { item.Id };
        while (items.TryGetValue(item.ParentId, out var parent) && seen.Add(parent.Id)) { path.Insert(0, parent.Name); item = parent; }
        return path;
    }

    private static string WithoutDeclaration(string xml)
    {
        xml = xml.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        return xml.StartsWith("<?xml", StringComparison.Ordinal) ? xml[(xml.IndexOf("?>", StringComparison.Ordinal) + 2)..] : xml;
    }

    private static XDocument Load(Stream stream)
    {
        try
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }
        catch (XmlException) { throw new RuleException("The file isn't a readable Rocket export."); }
    }

    private sealed class Item(XElement element)
    {
        private readonly List<XElement> _properties = Decode(element);
        public string Id { get; } = Text(element, "ItemId");
        public string ParentId { get; } = Text(element, "ParentItemId");
        public string Name { get; } = Text(element, "Text");
        public XElement? Get(string name) => _properties.FirstOrDefault(p => p.Name.LocalName == name);

        private static List<XElement> Decode(XElement element)
        {
            var found = new List<XElement>();
            foreach (var encoded in element.Descendants("XmlData"))
            {
                try
                {
                    var xml = Encoding.UTF8.GetString(Convert.FromBase64String(encoded.Value.Trim()));
                    if (Load(new MemoryStream(Encoding.UTF8.GetBytes(WithoutDeclaration(xml)))).Root is { } root) found.Add(root);
                }
                catch (Exception e) when (e is FormatException or RuleException) { /* Properties that RCM doesn't use. */ }
            }
            return found;
        }
    }
}
