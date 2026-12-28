using System.Text;
using Rcm.Core;
using Xunit;

public class CsvImportTests
{
    [Fact]
    public async Task A_thousand_servers_are_added_once()
    {
        var text = new StringBuilder("Environment;Folder;Name;Address;Protocol;Port\r\n");
        for (var i = 1; i <= 1000; i++) text.Append($"{(i % 2 == 0 ? "Contoso" : "Fabrikam")};Europe/Berlin;SRV{i};srv{i}.example;{(i == 2 ? "SSH" : "")};{(i == 2 ? "2222" : "")}\r\n");
        var store = new MemoryStore();
        var file = CsvImport.Read(text.ToString(), null);
        Assert.Equal((1000, 0), Count(await RocketImport.ImportAsync(store, file.Customers)));
        Assert.Equal((0, 1000), Count(await RocketImport.ImportAsync(store, file.Customers)));

        var vault = await store.LoadAsync();
        Assert.Equal((1000, 2), (vault.Servers.Count, vault.Customers.Count));
        var ssh = vault.Servers.Single(s => s.Name == "SRV2");
        Assert.Equal((Protocol.Ssh, 2222, "srv2.example"), (ssh.Protocol, ssh.Port, ssh.Address));
        Assert.Equal("Berlin", vault.Folders.Single(f => f.Id == ssh.FolderId).Name);
        static (int, int) Count(ImportResult r) => (r.Servers, r.AlreadyThere);
    }

    [Theory]
    [InlineData("Name,Address\nWEB1,web1.example")]
    [InlineData("\uFEFFServer\tIP\tNotes\nWEB1\tweb1.example\tx")]
    [InlineData("name;hostname\n\"WEB1\";\"web1.example\"\n;\n")]
    public void Common_layouts_are_read(string text)
    {
        var customer = Assert.Single(CsvImport.Read(text, "Contoso").Customers);
        Assert.Equal(("Contoso", "WEB1", "web1.example"), (customer.Name, customer.Servers.Single().Name, customer.Servers.Single().Address));
    }

    [Theory]
    [InlineData("Name;Address;Password\nA;a.example;x", "column with passwords")]
    [InlineData("A;a.example", "first line")]
    [InlineData("Name;Address\nA;a.example", "environment is missing")]
    [InlineData("Environment;Name;Address;Protocol\nC;A;a.example;Telnet\nC;B;not a name;", "Server 2 (B)")]
    [InlineData("Environment;Name;Address\n", "no servers")]
    public void Mistakes_are_shown_before_anything_is_saved(string text, string reason) =>
        Assert.Contains(reason, Assert.Throws<RuleException>(() => CsvImport.Read(text, null)).Message);

    [Fact]
    public void Danish_letters_survive_both_ways_Excel_saves()
    {
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Latin1 }) Assert.Equal("Århus;Ærø", CsvImport.Decode(encoding.GetBytes("Århus;Ærø")));
    }
}
