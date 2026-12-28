using Rcm.Core;
using Xunit;

public class TierLayoutTests
{
    private static string Show(params SharedPlace[] places) =>
        string.Join("; ", TierLayout.Read(places).OrderBy(t => t.Key).Select(t => $"{t.Key}={t.Value.CustomerId} {t.Value.CustomerName}{(t.Value.IsTier0 ? " T0" : "")}"));

    [Fact]
    public void Tiers_in_the_same_folder_are_one_customer() => Assert.Equal("a=b Contoso T0; b=b Contoso",
        Show(new("a", "Contoso - Tier 0", "g"), new("b", "Contoso - Tier 1", "g"), new("c", "Fabrikam", "g")));

    [Fact]
    public void Customers_in_one_folder_are_kept_apart() => Assert.Equal("a=b Contoso T0; b=b Contoso; c=d Fabrikam T0; d=d Fabrikam",
        Show(new("a", "Contoso - Tier 0", "g"), new("b", "Contoso - Tier 1", "g"), new("c", "Fabrikam - Tier 0", "g"), new("d", "Fabrikam - Tier 1", "g")));

    // What others share arrives at the top or somewhere else, and must never join a customer by its name alone.
    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "g")]
    [InlineData("other", "g")]
    public void A_folder_from_someone_else_does_not_join_by_name(string? tier0, string? tier1) => Assert.Equal("a=a Contoso - Tier 0 T0; b=b Contoso",
        Show(new("a", "Contoso - Tier 0", tier0), new("b", "Contoso - Tier 1", tier1)));

    [Fact]
    public void Two_with_the_same_name_are_not_guessed() => Assert.Equal("a=a Contoso - Tier 0 T0; b=b Contoso; c=c Contoso - Tier 0 T0",
        Show(new("a", "Contoso - Tier 0", "g"), new("b", "Contoso - Tier 1", "g"), new("c", "Contoso - Tier 0", "g")));

    [Fact]
    public async Task Tier_1_stays_in_place()
    {
        var store = new MemoryStore();
        await Environments.CreateAsync(store, new("Contoso", true, null, null, [], []), null);
        var vault = await store.LoadAsync();
        var tier1 = vault.Folders.Single(f => f.Name == "Tier 1");
        Assert.Equal(vault.Customers.Single().Id, tier1.Id);
        Assert.Empty(Folders.TargetsFor(tier1, vault));
        await Assert.ThrowsAsync<RuleException>(() => Folders.RenameAsync(store, tier1, "Other", vault));
    }
}