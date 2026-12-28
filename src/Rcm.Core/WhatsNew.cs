namespace Rcm.Core;

public static class WhatsNew
{
    /// <summary>True until the user has opened What's new at this version or a later one.</summary>
    /// <param name="seen">What was saved last time. Null or unreadable counts as never opened.</param>
    public static bool IsUnread(string? newest, string? seen) =>
        Version.TryParse(newest, out var latest) && (!Version.TryParse(seen?.Trim(), out var last) || latest > last);

    /// <summary>The highest version, by number, so 1.0.12 is newer than 1.0.7.</summary>
    public static string? Newest(IEnumerable<string> versions) =>
        versions.Select(v => Version.TryParse(v, out var version) ? version : null).Max()?.ToString();
}
