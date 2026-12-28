using System.Text.Json;

namespace Rcm.Core;

/// <summary>A fixed size for a remote screen, in pixels.</summary>
public sealed record ScreenSize(int Width, int Height)
{
    public static IReadOnlyList<ScreenSize> Common { get; } = [new(1280, 720), new(1366, 768), new(1600, 900), new(1920, 1080), new(2560, 1440)];

    public override string ToString() => $"{Width} × {Height}";

    /// <summary>The largest picture of this size that fits, without changing its shape.</summary>
    public (double Width, double Height) Fit(double width, double height)
    {
        var scale = Math.Max(0, Math.Min(width / Width, height / Height));
        return (Width * scale, Height * scale);
    }
}

/// <summary>
/// How the user wants to see servers on this PC. Another PC has another screen, so it isn't stored in Keeper.
/// The file holds only Keeper's record ids, never a name or address.
/// </summary>
public sealed class DisplayChoices
{
    private sealed record Data(bool HideList, ScreenSize? All, Dictionary<string, ScreenSize?> Servers);

    private readonly string? _path;
    private Data _data = new(false, null, []);

    /// <param name="path">Null keeps them in memory only.</param>
    public DisplayChoices(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path));
            if (data?.Servers is not null && data.Servers.Values.Append(data.All).All(s => s is null or { Width: >= 200 and <= 8192, Height: >= 200 and <= 8192 })) _data = data;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { /* A damaged file costs only the choices. */ }
    }

    /// <summary>The list of servers hides itself until the mouse is at the left edge.</summary>
    public bool HideList => _data.HideList;

    /// <summary>Null means that the remote screen follows the window.</summary>
    public ScreenSize? For(Server server) => _data.Servers.TryGetValue(server.Id, out var own) ? own : _data.All;

    public void Choose(Server server, ScreenSize? size) => Save(_data with { Servers = new(_data.Servers) { [server.Id] = size } });

    /// <summary>Also for the servers that had a choice of their own.</summary>
    public void ChooseForAll(ScreenSize? size) => Save(_data with { All = size, Servers = [] });

    public void SetHideList(bool hide) => Save(_data with { HideList = hide });

    private void Save(Data data)
    {
        if (_path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(data));
            File.Move(_path + ".new", _path, true);
        }
        _data = data;
    }
}
