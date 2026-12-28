using System.Text.Json;

namespace Rcm.Core;

/// <summary>When accounts marked "Ask for Windows Hello" are confirmed. The strictest comes first.</summary>
public enum HelloMode { EachTime, UntilLocked, Never }

/// <summary>
/// Decides if Windows Hello is needed. The choices belong to this PC and are never stored in Keeper,
/// so nobody can loosen them for someone else.
/// </summary>
public sealed class HelloCheck
{
    private sealed record Stored(HelloMode Default, Dictionary<string, HelloMode> Customers);

    private readonly string? _path;
    private readonly HashSet<string> _confirmed = [];
    private Stored _choices = new(HelloMode.UntilLocked, []);

    /// <param name="path">Null keeps the choices in memory only.</param>
    public HelloCheck(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            _choices = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)) is { Customers: not null } read && read.Customers.Values.Append(read.Default).All(Enum.IsDefined)
                ? read : throw new JsonException();
        }
        // A damaged file must not turn the check off.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { _choices = new(HelloMode.EachTime, []); }
    }

    public HelloMode Default => _choices.Default;

    /// <summary>The customer's own choice, or null when it follows the default.</summary>
    public HelloMode? ChoiceOf(string customerId) => _choices.Customers.TryGetValue(customerId, out var mode) ? mode : null;

    public HelloMode ModeOf(string customerId) => ChoiceOf(customerId) ?? Default;

    public bool IsNeeded(Account account) => account.ConfirmEachUse && ModeOf(account.CustomerId) switch
    {
        HelloMode.Never => false,
        HelloMode.UntilLocked => !_confirmed.Contains(account.CustomerId),
        _ => true,
    };

    public void Confirmed(string customerId) => _confirmed.Add(customerId);

    /// <summary>RCM is locked, so everything must be confirmed again.</summary>
    public void Forget() => _confirmed.Clear();

    /// <summary>A looser choice must be confirmed itself, or anyone at an unlocked PC could turn the check off.</summary>
    /// <param name="customerId">Null for the default.</param>
    /// <param name="mode">Null lets the customer follow the default.</param>
    public bool IsLooser(string? customerId, HelloMode? mode) => (mode ?? Default) > (customerId is null ? Default : ModeOf(customerId));

    public void Choose(string? customerId, HelloMode? mode)
    {
        var customers = new Dictionary<string, HelloMode>(_choices.Customers);
        if (customerId is not null) { if (mode is { } own) customers[customerId] = own; else customers.Remove(customerId); }
        var changed = new Stored(customerId is null ? mode ?? Default : Default, customers);
        if (_path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(changed));
            File.Move(_path + ".new", _path, true);
        }
        _choices = changed;
    }
}