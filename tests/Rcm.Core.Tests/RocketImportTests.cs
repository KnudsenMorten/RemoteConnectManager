using System.Text;
using System.Xml.Linq;
using Rcm.Core;
using Xunit;

public class RocketImportTests
{
    private static string Item(string id, string parent, string name, params string[] properties) =>
        $"<BaseItem><ItemId>{id}</ItemId><ParentItemId>{parent}</ParentItemId><Text>{name}</Text><PropertiesData>" +
        string.Concat(properties.Select(p => "<PropertiesItemData><XmlData>" +
            Convert.ToBase64String(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + p)).ToArray()) +
            "</XmlData></PropertiesItemData>")) + "</PropertiesData></BaseItem>";

    private static string Connection(string address, string protocol) =>
        $"<ConnectionProperties><Destination>{address}</Destination><Protocol>{protocol}</Protocol></ConnectionProperties>";

    private static MemoryStream Export()
    {
        var inner = "<?xml version=\"1.0\" encoding=\"utf-16\"?><XmlDataStruct><BaseItems>" +
            Item("1", "0", "Connections") + Item("2", "1", "Contoso") + Item("3", "2", "West") +
            Item("4", "3", "DC1", Connection("dc1.contoso.example", "RDP"), "<RDPConnectionProperties><Port>3452</Port></RDPConnectionProperties>") +
            Item("5", "2", "LNX1", Connection("10.0.0.5:2222", "SSH")) +
            Item("6", "2", "OLD", Connection("10.0.0.6", "Telnet")) +
            Item("10", "0", "Credentials") + Item("11", "10", "CONTOSO ") +
            Item("12", "11", "adm", "<CredentialsSaveProperties><Username>adm</Username><Domain>CONTOSO</Domain><Password>c2VjcmV0</Password><UseLocalComputer>false</UseLocalComputer></CredentialsSaveProperties>") +
            "</BaseItems></XmlDataStruct>";
        return new MemoryStream(Encoding.UTF8.GetBytes(new XElement("SettingsData", new XElement("Data", inner)).ToString()));
    }

    [Fact]
    public void Reads_servers_accounts_and_folders()
    {
        var file = RocketImport.Read(Export());
        var customer = Assert.Single(file.Customers);
        Assert.Equal(new[] { "DC1", "LNX1" }, customer.Servers.Select(s => s.Name));
        Assert.Equal(("dc1.contoso.example", 3452, "West"), (customer.Servers[0].Address, customer.Servers[0].Port, customer.Servers[0].Path.Single()));
        Assert.Equal(("10.0.0.5", 2222), (customer.Servers[1].Address, customer.Servers[1].Port));
        Assert.Equal("adm", Assert.Single(customer.Accounts).UserName);
        Assert.Contains("Telnet", Assert.Single(file.Skipped));
    }

    [Fact]
    public async Task Importing_twice_adds_nothing_new()
    {
        var store = new MemoryStore();
        var customers = RocketImport.Read(Export()).Customers;
        Assert.Equal(new ImportResult(2, 1, 0), await RocketImport.ImportAsync(store, customers));
        Assert.Equal(new ImportResult(0, 0, 3), await RocketImport.ImportAsync(store, customers));
        var vault = await store.LoadAsync();
        Assert.Single(vault.Customers);
        Assert.True((await store.GetSecretAsync(vault.Accounts[0].Id)).IsEmpty);
    }

    [Fact]
    public void Other_files_are_refused() =>
        Assert.Throws<RuleException>(() => RocketImport.Read(new MemoryStream("hello"u8.ToArray())));

    private static RocketServer Rocket(string name, string address, params string[] path) => new("Contoso", path, name, address, 0, Protocol.Rdp);

    [Fact]
    public void A_name_in_the_address_field_gives_way_to_the_real_address()
    {
        var inner = "<XmlDataStruct><BaseItems>" + Item("1", "0", "Connections") + Item("2", "1", "Contoso") +
            Item("3", "2", "Old file server", "<ConnectionProperties><Destination>Old file server</Destination><IpAddress>10.0.0.9</IpAddress><Protocol>RDP</Protocol></ConnectionProperties>") + "</BaseItems></XmlDataStruct>";
        var file = RocketImport.Read(new MemoryStream(Encoding.UTF8.GetBytes(new XElement("SettingsData", new XElement("Data", inner)).ToString())));
        Assert.Equal(("10.0.0.9", 0), (file.Customers.Single().Servers.Single().Address, file.Skipped.Count));
    }

    [Fact]
    public async Task What_was_changed_in_RCM_is_not_added_again()
    {
        var store = new MemoryStore();
        RocketCustomer[] export = [new("Contoso", [Rocket("DC1", "10.0.0.1"), Rocket("APP1", "10.0.0.2"), Rocket("SQL1", "10.0.0.3")], [new("Contoso", "adm", AccountType.ActiveDirectory, "adm", "CONTOSO")])];
        await RocketImport.ImportAsync(store, export);
        var vault = await store.LoadAsync();
        await store.SaveServerAsync(vault.Servers.Single(s => s.Name == "DC1") with { Name = "CON-DC1" });
        await store.SaveServerAsync(vault.Servers.Single(s => s.Name == "APP1") with { Address = "app1.contoso.example" });
        await store.SaveAccountAsync(vault.Accounts[0] with { Name = "Administrator" }, null);
        Assert.True(RocketImport.Compare(export, await store.LoadAsync()).Single().IsComplete);
        Assert.Equal(new ImportResult(0, 0, 4), await RocketImport.ImportAsync(store, export));
    }

    [Fact]
    public async Task One_server_in_RCM_does_not_count_for_two()
    {
        var store = new MemoryStore();
        await RocketImport.ImportAsync(store, [new("Contoso", [Rocket("DC1", "10.0.0.1")], [])]);
        RocketCustomer[] export = [new("Contoso", [Rocket("DC1", "10.0.0.1"), Rocket("ALIAS", "10.0.0.1")], [])];
        Assert.Equal("ALIAS", Assert.Single(RocketImport.Compare(export, await store.LoadAsync()).Single().Servers).Name);
        Assert.Equal(new ImportResult(1, 0, 1), await RocketImport.ImportAsync(store, export));
    }

    [Fact]
    public async Task A_renamed_environment_is_pointed_out()
    {
        var store = new MemoryStore();
        await RocketImport.ImportAsync(store, [new("Contoso Ltd", [Rocket("DC1", "10.0.0.1"), Rocket("APP1", "10.0.0.2")], [])]);
        var state = RocketImport.Compare([new("Contoso", [Rocket("DC1", "10.0.0.1"), Rocket("APP1", "10.0.0.2")], [])], await store.LoadAsync()).Single();
        Assert.Equal((false, true, "Contoso Ltd"), (state.IsNew, state.IsComplete, state.RenamedTo));
    }

    [Fact]
    public async Task Folders_can_become_environments_and_the_report_counts_them()
    {
        var hosting = new RocketCustomer("Hosting", [Rocket("A", "10.0.0.1", "Fabrikam", "West"), Rocket("B", "10.0.0.2", "Northwind"), Rocket("C", "10.0.0.3")], []);
        var parts = RocketImport.Join(RocketImport.Split(hosting).Append(new("FABRIKAM", [Rocket("D", "10.0.0.4")], [])));
        Assert.Equal(["Hosting 1", "Fabrikam 2", "Northwind 1"], parts.Select(p => $"{p.Name} {p.Servers.Count}"));
        Assert.Equal("West", parts[1].Servers[0].Path.Single());

        var store = new MemoryStore();
        await RocketImport.ImportAsync(store, [parts[1]]);
        Assert.Equal("2 of 4 servers from Rocket are in RCM. The other 2 are in 2 environments that aren't complete.\n\nLeft out, 3: 2 Telnet (not supported), 1 listed twice.",
            RocketImport.Report(parts, ["X: Telnet (not supported)", "Y: Telnet (not supported)", "Z: listed twice"], await store.LoadAsync()));
        await RocketImport.ImportAsync(store, parts);
        Assert.StartsWith("4 of 4 servers", RocketImport.Report(parts, [], await store.LoadAsync()));
    }
}
