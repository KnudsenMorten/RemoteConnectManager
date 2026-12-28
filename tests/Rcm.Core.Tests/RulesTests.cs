using Rcm.Core;
using Xunit;

public class RulesTests
{
    private static Server Rdp(string address = "srv1.contoso.example") => new() { Id = "s", CustomerId = "c1", Name = "SRV1", Address = address };
    private static Account Ad(string user = "adm", string domain = "CONTOSO", string customer = "c1") =>
        new() { Id = "a", CustomerId = customer, Name = "adm", Type = AccountType.ActiveDirectory, UserName = user, Domain = domain };

    [Fact]
    public void Account_from_another_customer_is_refused() =>
        Assert.Throws<RuleException>(() => Rules.Prepare(Rdp(), Ad(customer: "c2")));

    [Fact]
    public void Accounts_from_other_customers_are_not_offered()
    {
        var vault = VaultSnapshot.Empty with { Accounts = [Ad(), Ad(customer: "c2") with { Id = "b" }] };
        Assert.Equal(new[] { "a" }, Rules.AccountsFor(Rdp(), vault).Select(a => a.Id));
        Assert.Null(Rules.DefaultAccount(Rdp() with { DefaultAccountId = "b" }, vault));
    }

    [Theory]
    [InlineData("adm", "CONTOSO", "adm", "CONTOSO")]
    [InlineData("FABRIKAM\\adm", "", "adm", "FABRIKAM")]
    [InlineData("adm@contoso.example", "CONTOSO", "adm@contoso.example", "")]
    public void Domain_formats_are_understood(string user, string domain, string expectedUser, string expectedDomain)
    {
        var signIn = Rules.Prepare(Rdp(), Ad(user, domain));
        Assert.Equal((expectedUser, expectedDomain), (signIn.UserName, signIn.Domain));
    }

    [Fact]
    public void Entra_needs_a_name()
    {
        var entra = Ad("a@b.example") with { Type = AccountType.EntraId };
        Assert.True(Rules.Prepare(Rdp(), entra).UseEntra);
        Assert.Throws<RuleException>(() => Rules.Prepare(Rdp("10.0.0.4"), entra));
    }

    [Fact]
    public void Rdp_account_is_refused_for_ssh() =>
        Assert.Throws<RuleException>(() => Rules.Prepare(Rdp() with { Protocol = Protocol.Ssh }, Ad()));

    [Fact]
    public void Changed_host_key_stops_the_connection()
    {
        var server = Rdp() with { Protocol = Protocol.Ssh };
        Assert.False(Rules.IsKnownHostKey(server, "k1"));
        Assert.True(Rules.IsKnownHostKey(server with { HostKey = "k1" }, "k1"));
        Assert.Throws<RuleException>(() => Rules.IsKnownHostKey(server with { HostKey = "k1" }, "k2"));
    }

    [Fact]
    public void New_servers_share_nothing_by_default()
    {
        Assert.False(Rdp().AllowClipboard);
        Assert.False(Rdp().AllowDrives);
    }

    [Fact]
    public void Secrets_are_not_printed() => Assert.DoesNotContain("hunter2", new Secret("hunter2").ToString());
}
