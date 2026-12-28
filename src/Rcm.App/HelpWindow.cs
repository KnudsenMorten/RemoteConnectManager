using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Rcm.Core;

namespace Rcm.App;

/// <summary>What's new, the documentation, a word list and support. All of it is installed with RCM, so it also works without internet.</summary>
internal sealed class HelpWindow : Window
{
    private const string Host = "help.rcm";
    private readonly WebView2 _view = new();

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "help");
    private static string SeenFile => Path.Combine(AppPaths.Folder, "whats-new-seen.txt");

    public static string? NewestVersion { get; } = Directory.Exists(Path.Combine(Folder, "whats-new"))
        ? WhatsNew.Newest(Directory.GetFiles(Path.Combine(Folder, "whats-new"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!)) : null;

    public HelpWindow(Window owner)
    {
        Owner = owner;
        Title = "Help - Remote Connect Manager";
        Icon = owner.Icon;
        (Width, Height, MinWidth, MinHeight) = (1080, 760, 720, 480);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Content = _view;
        Closed += (_, _) => _view.Dispose();
    }

    /// <param name="page">whats-new, docs, words or support.</param>
    public async Task OpenAsync(string page)
    {
        if (_view.CoreWebView2 is { } open) { Activate(); await open.ExecuteScriptAsync($"openHelp({JsonSerializer.Serialize(page)})"); return; }
        Show();
        var web = await LocalPage.PrepareAsync(_view, Host, "help");
        web.NavigationStarting += (_, e) => { if (e.IsUserInitiated && !e.Uri.StartsWith($"https://{Host}/", StringComparison.Ordinal)) Contact.Open(e.Uri); };
        await web.AddScriptToExecuteOnDocumentCreatedAsync("window.rcm = " + Texts(page));
        var ready = new TaskCompletionSource<bool>();
        web.NavigationCompleted += Done;
        web.Navigate($"https://{Host}/index.html");
        if (!await ready.Task) throw new RuleException("Help couldn't be opened. For support, see " + Contact.Support + ".");
        web.NavigationCompleted -= Done;
        void Done(object? _, CoreWebView2NavigationCompletedEventArgs e) => ready.TrySetResult(e.IsSuccess);
    }

    internal async Task<string> AskPageAsync(string script) => await _view.CoreWebView2.ExecuteScriptAsync(script);
    internal async Task SavePictureAsync(string file)
    {
        using var picture = File.Create(file);
        await _view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, picture);
    }

    private static string Texts(string page) => new JsonObject
    {
        ["version"] = MainWindow.VersionText.Replace("Version ", ""),
        ["support"] = Contact.Support,
        ["supportLink"] = Contact.SupportLink,
        ["pro"] = Edition.IsPro,
        ["edition"] = Edition.Name,
        ["website"] = Contact.Website,
        ["tab"] = page,
        ["releases"] = new JsonArray(Directory.GetFiles(Path.Combine(Folder, "whats-new"), "*.json").Select(f => JsonNode.Parse(File.ReadAllText(f))).ToArray()),
        ["docs"] = new JsonArray(Directory.GetFiles(Path.Combine(Folder, "docs"), "*.md").Select(ReadDocument).OrderBy(d => d.Order).Select(d => (JsonNode)new JsonObject { ["title"] = d.Title, ["text"] = d.Text }).ToArray()),
        ["words"] = File.ReadAllText(Path.Combine(Folder, "words.md")),
    }.ToJsonString();

    /// <summary>The same files as on invardia.com: a few lines about the page between two lines of ---, then the text.</summary>
    private static (string Title, int Order, string Text) ReadDocument(string file)
    {
        var parts = File.ReadAllText(file).ReplaceLineEndings("\n").Split("---\n", 3);
        string Value(string name) => parts[1].Split('\n').First(l => l.StartsWith(name + ":", StringComparison.Ordinal))[(name.Length + 1)..].Trim(' ', '"');
        return (Value("title"), int.Parse(Value("order"), System.Globalization.CultureInfo.InvariantCulture), parts[2]);
    }

    public static bool HasUnread()
    {
        try { return WhatsNew.IsUnread(NewestVersion, File.Exists(SeenFile) ? File.ReadAllText(SeenFile) : null); }
        // A mark that can never go away is worse than none.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void MarkRead()
    {
        try { Directory.CreateDirectory(AppPaths.Folder); File.WriteAllText(SeenFile, NewestVersion); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* It is shown again next time. */ }
    }
}
