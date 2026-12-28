namespace Rcm.Core;

/// <param name="GroupId">The ordinary folder in the user's own vault that holds it, or null at the top.</param>
public sealed record SharedPlace(string Id, string Name, string? GroupId);

public sealed record TierPlace(string CustomerId, string CustomerName, bool IsTier0);

/// <summary>
/// A customer is an ordinary folder with a shared folder per tier: Contoso, with "Contoso - Tier 1" and "Contoso - Tier 0".
/// The tiers belong together when they are in the same folder. Only the user can place them there, so nobody can
/// share a folder that claims to belong to a customer.
/// </summary>
public static class TierLayout
{
    private const string Tier0 = " - " + Environments.Tier0Folder, Tier1 = " - " + Environments.Tier1Folder;

    public static string Tier0Name(string customer) => customer + Tier0;
    public static string Tier1Name(string customer) => customer + Tier1;

    public static string CustomerName(string name) => Ends(name, Tier0) || Ends(name, Tier1) ? name[..^Tier0.Length] : name;

    /// <summary>The shared folders that are a tier. The others are customers of their own.</summary>
    public static IReadOnlyDictionary<string, TierPlace> Read(IReadOnlyList<SharedPlace> places)
    {
        var found = places.Where(p => Ends(p.Name, Tier1)).ToDictionary(p => p.Id, p => new TierPlace(p.Id, CustomerName(p.Name), false));
        foreach (var tier0 in places.Where(p => Ends(p.Name, Tier0)))
        {
            bool Together(SharedPlace p) => tier0.GroupId is not null && p.GroupId == tier0.GroupId && string.Equals(CustomerName(p.Name), CustomerName(tier0.Name), StringComparison.OrdinalIgnoreCase);
            var main = places.Where(p => Ends(p.Name, Tier1) && Together(p)).ToList();
            var alone = main.Count != 1 || places.Count(p => Ends(p.Name, Tier0) && Together(p)) != 1;
            found[tier0.Id] = alone ? new(tier0.Id, tier0.Name, true) : new(main[0].Id, found[main[0].Id].CustomerName, true);
        }
        return found;
    }

    private static bool Ends(string name, string tier) => name.Length > tier.Length && name.EndsWith(tier, StringComparison.OrdinalIgnoreCase);
}