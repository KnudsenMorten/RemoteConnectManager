using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Rcm.Core;
using Rcm.Keeper;

namespace Rcm.App;

/// <summary>Work offline: an encrypted copy on this PC, for when Keeper can't be reached.</summary>
public partial class MainWindow
{
    private readonly OfflineCopy _offline;
    internal OfflineCopy OfflineCopy => _offline;
    private OfflineStore? Offline => _store as OfflineStore;

    private static string When(DateTime utc) => utc.ToLocalTime().ToString("d MMMM, HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private void DropExpiredCopy()
    {
        try { _offline.DropExpired(DateTime.UtcNow); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SessionLog.Write("offline copy not removed", null, null, e.GetType().Name); }
    }

    /// <summary>Null when the user goes back to the sign-in.</summary>
    private async Task<IVaultStore?> OpenOfflineAsync()
    {
        var note = "";
        while (true)
        {
            var answer = await _unlock.AskAsync(new Prompt("Work offline", note + $"Enter the Keeper master password of {_offline.Email}. The copy is from {When(_offline.SavedAt)}.", true, true, "Open", "Back"), CancellationToken.None);
            if (answer.Button == 1) return null;
            _unlock.ShowProgress("Opening the copy…");
            try
            {
                var store = await Task.Run(() => _offline.Open(answer.Text, DateTime.UtcNow));
                SessionLog.Write("unlocked offline", null, null);
                return store;
            }
            catch (RuleException e) { note = e.Message + "\n\n"; SessionLog.Write("offline copy not opened", null, null, e.Message); }
        }
    }

    /// <summary>Runs after every sync. A problem with the copy must not stop the work.</summary>
    private async Task SaveOfflineAsync()
    {
        if (_store is not { } store) return;
        try { await _offline.SaveAsync(store, _vault, DateTime.UtcNow); }
        catch (Exception e) { SessionLog.Write("offline copy not saved", null, null, e.GetType().Name); }
    }

    private void FollowKeeper()
    {
        if (_store is not { } store || Offline is not null) return;
        string? reason;
        try { reason = _offline.Follow(store); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = "The offline copy must be deleted, but couldn't be: " + e.Message; }
        if (reason is null) return;
        SessionLog.Write("offline copy turned off", null, null, reason);
        _ = Dispatcher.BeginInvoke(() => MessageBox.Show(this, "Work offline was turned off.\n\n" + reason, "RCM"));
    }

    internal static FormDialog OfflineForm(Window? owner, bool isOn, DateTime savedAt, out Func<string> masterPassword)
    {
        var form = new FormDialog(owner, "Work offline", isOn ? "Turn off" : "Turn on", () => { });
        PasswordBox? box = null;
        if (isOn)
        {
            form.Note(savedAt == default ? "Work offline is on. The copy is made at the next sync." : $"Work offline is on. The copy is from {When(savedAt)}, and is replaced at every sync.");
            form.Note("Turn it off to delete the copy from this PC.");
        }
        else
        {
            form.Note("RCM saves an encrypted copy of your servers, accounts and passwords on this PC. Then you can connect when Keeper can't be reached.");
            form.Note("Only your Keeper master password opens the copy, and only for your Windows user on this PC. You can connect, but not change anything. It stops working after 7 days without a sync.");
            form.Note("The risk: Keeper isn't asked for your second factor. Somebody who has this PC, your Windows sign-in and your master password can use the copy. An account or access that is taken away from you still works in it until the next sync.");
            box = form.Password("Keeper master password", "It isn't saved.");
        }
        masterPassword = () => box?.Password ?? "";
        return form;
    }

    private async Task OfflineAsync()
    {
        var store = Store;
        var isOn = _offline.IsOnFor(store);
        if (OfflineForm(this, isOn, _offline.SavedAt, out var password).ShowDialog() != true || !ReferenceEquals(store, _store)) return;
        try
        {
            if (isOn) _offline.TurnOff();
            else { await _offline.TurnOnAsync(store, password()); if (ReferenceEquals(store, _store)) await _offline.SaveAsync(store, _vault, DateTime.UtcNow); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new RuleException("The copy couldn't be changed: " + e.Message); }
        SessionLog.Write(isOn ? "offline copy turned off" : "offline copy turned on", null, null);
        MessageBox.Show(this, isOn ? "Work offline is off, and the copy is deleted." : "Work offline is on. Next time you unlock RCM, you can choose Work offline.", "RCM");
    }

    internal async Task UseForTestAsync(IVaultStore store) { _store = store; await ReloadAsync(); }
}
