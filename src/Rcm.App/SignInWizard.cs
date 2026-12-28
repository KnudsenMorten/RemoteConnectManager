using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rcm.Keeper;

namespace Rcm.App;

/// <summary>Asks whose vault to open. On a new PC it is a short setup in three steps, later only the email.</summary>
internal sealed class SignInWizard(UnlockPanel panel, string settingsPath)
{
    private KeeperRegion? _region;

    /// <summary>True until the first sign-in on this PC has worked.</summary>
    public bool IsNewPc { get; private set; } = KeeperSignIn.LastEmail(settingsPath) == "";

    /// <param name="offline">The text of the button for the copy on this PC, when there is one. Then the email can be empty: the user chose the copy.</param>
    public async Task<(string Email, KeeperRegion Region)> AskAsync(string note, string? offline = null)
    {
        _region ??= IsNewPc ? KeeperSignIn.PresetRegion(settingsPath) ?? await AskRegionAsync() : KeeperSignIn.LastRegion(settingsPath);
        while (true)
        {
            panel.Step = IsNewPc ? "Step 2 of 3" : "";
            // The region is only worth a button when the sign-in may have failed because of it.
            string[] buttons = IsNewPc ? ["Continue", "Back"] : note != "" ? ["Continue", "Change Keeper region"] : ["Continue"];
            if (offline is not null) buttons = [.. buttons, offline];
            var prompt = new Prompt(IsNewPc ? "Your Keeper account" : "Unlock Remote Connect Manager",
                note + (IsNewPc ? $"Enter the email you use for Keeper in {_region.Name}. RCM stores everything in that vault." : "Sign in to Keeper with the email of your vault."), true, false, buttons);
            var answer = await panel.AskAsync(prompt, KeeperSignIn.LastEmail(settingsPath), CancellationToken.None);
            if (offline is not null && answer.Button == buttons.Length - 1) return ("", _region);
            if (answer.Button == 1) { _region = await AskRegionAsync(); note = ""; }
            else if (answer.Text != "")
            {
                panel.Step = IsNewPc ? "Step 3 of 3" : "";
                return (answer.Text, _region);
            }
        }
    }

    public void Done()
    {
        IsNewPc = false;
        panel.Step = "";
    }

    private async Task<KeeperRegion> AskRegionAsync()
    {
        panel.Step = IsNewPc ? "Step 1 of 3" : "";
        var regions = KeeperSignIn.Regions;
        var answer = await panel.AskAsync(new Prompt("Where is your Keeper vault?", "It's the end of the address you use for Keeper in the browser.", false, false,
            regions.Select(r => $"{r.Name}  ({r.Server})").ToArray()), CancellationToken.None);
        return regions[answer.Button];
    }
}
