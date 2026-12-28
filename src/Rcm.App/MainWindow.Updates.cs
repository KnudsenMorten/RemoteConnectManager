using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Rcm.App;

public partial class MainWindow
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(4);
    private IUpdater? _updater;
    private IReadOnlyList<string> _changes = [];
    private DateTime _lastCheck = DateTime.MinValue;
    private string? _installed;
    private bool _updateBusy;

    /// <summary>The new version to start when this one has closed.</summary>
    internal static string? StartAfterExit { get; private set; }

    internal static string VersionText { get; } = $"Version {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";

    private void SetUpUpdates()
    {
        _updater = _demo ? null : Updater.Create() ?? (IUpdater?)WebUpdater.Create();
        LoadLicence();
        ShowVersion();
        VersionButton.ToolTip = "Version and updates" + (Updater.BuiltFrom.Length >= 7 ? $" (commit {Updater.BuiltFrom[..7]})" : "");
        if (_demo) ShowUpdate(["Example of an update: a clearer message when a server can't be reached"]);
    }

    private void ShowVersion()
    {
        var text = $"RCM {Edition.Name}, {VersionText.ToLowerInvariant()}";
        AddNotice(ref text);
        VersionButton.Content = text;
    }

    // Pro shows its licence here. Community has none.
    partial void LoadLicence();
    partial void AddNotice(ref string text);
    partial void AddVersionItems(ContextMenu menu);

    private async Task CheckForUpdateAsync(bool asked)
    {
        if (_updater is null || _updateBusy || _installed is not null || (!asked && DateTime.UtcNow - _lastCheck < CheckEvery)) return;
        _updateBusy = true;
        _lastCheck = DateTime.UtcNow;
        try { ShowUpdate(await _updater.CheckAsync()); }
        catch (Exception e)
        {
            // Being offline isn't worth a message unless the user asked.
            SessionLog.Write("update check failed", null, null, e.GetType().Name);
            if (asked) throw;
        }
        finally { _updateBusy = false; }
    }

    internal void ShowUpdate(IReadOnlyList<string> changes)
    {
        _changes = changes;
        UpdateButton.Content = "Update available";
        UpdateButton.Visibility = changes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnVersion(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { FontSize = 13, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(Item("Check for updates", AskForUpdateAsync));
        AddVersionItems(menu);
        if (menu.Items.Count > 1) OpenMenu(menu, VersionButton); else await TryAsync(AskForUpdateAsync);
    }

    private async Task AskForUpdateAsync()
    {
        if (_demo) { MessageBox.Show(this, "The demo doesn't look for updates.", "RCM"); return; }
        if (_updater is null) { MessageBox.Show(this, "This copy wasn't installed on this PC, so it can't update itself.", "RCM"); return; }
        await CheckForUpdateAsync(true);
        if (_changes.Count == 0 && _installed is null) MessageBox.Show(this, "You have the newest version.", "RCM");
    }

    private async void OnUpdate(object sender, RoutedEventArgs e) => await TryAsync(async () =>
    {
        if (_installed is not null) { Restart(); return; }
        if (_updateBusy) return;
        if (UpdateForm(this, _changes).ShowDialog() != true) return;
        if (_updater is null) { MessageBox.Show(this, "This is the demo, so nothing is installed.", "RCM"); return; }
        _updateBusy = true;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Updating…";
        try
        {
            _installed = await _updater.InstallAsync();
            UpdateButton.Content = "Restart to update";
            SessionLog.Write("update installed", null, null);
        }
        catch (Exception) { UpdateButton.Content = "Update available"; throw; }
        finally { UpdateButton.IsEnabled = true; _updateBusy = false; }
    });

    internal static FormDialog UpdateForm(Window? owner, IReadOnlyList<string> changes)
    {
        var form = new FormDialog(owner, "Update RCM", "Update", () => { });
        form.Note("New in this version:");
        foreach (var change in changes.Take(12)) form.Note("•  " + change);
        if (changes.Count > 12) form.Note($"and {changes.Count - 12} more");
        form.Note("RCM installs the update in the background, and you can keep working. Your sessions close only when you choose Restart.");
        return form;
    }

    private void Restart()
    {
        StartAfterExit = _installed;
        Close();
    }
}
