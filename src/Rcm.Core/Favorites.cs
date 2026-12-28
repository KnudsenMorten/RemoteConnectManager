using System.Text.Json;

namespace Rcm.Core;

/// <summary>
/// The servers a user wants at the top of the list. The file on the PC holds only Keeper's record ids, never a name or address.
/// It isn't stored in Keeper, because the servers can be shared and everybody has their own favorites.
/// </summary>
public sealed class Favorites
{
    private readonly string? _path;
    private HashSet<string> _servers = [];

    /// <param name="path">Null keeps them in memory only.</param>
    public Favorites(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try { _servers = [.. JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? []]; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { /* A damaged file costs only the favorites. */ }
    }

    public bool Contains(Server server) => _servers.Contains(server.Id);

    /// <summary>The favorites the user still has access to, by name.</summary>
    public IReadOnlyList<Server> In(VaultSnapshot vault) => [.. vault.Servers.Where(Contains).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Adds the server, or removes it when it is there.</summary>
    public void Toggle(Server server)
    {
        var changed = new HashSet<string>(_servers);
        if (!changed.Remove(server.Id)) changed.Add(server.Id);
        if (_path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(changed));
            File.Move(_path + ".new", _path, true);
        }
        _servers = changed;
    }
}
