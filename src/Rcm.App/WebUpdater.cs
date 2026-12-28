using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Rcm.Core;

namespace Rcm.App;

/// <summary>
/// Updates a copy that was installed with the setup file. Whoever controls the website must not be able to change RCM,
/// so a setup file is only started when it is the one in the list that Invardia signed. When Windows can see who signed the
/// file itself, that must be the publisher.
/// </summary>
internal sealed class WebUpdater(Uri list, Version current, HttpClient http, string folder, RSA key) : IUpdater
{
    private const string Publisher = "2linkIT ApS";
    private const long Largest = 500_000_000;
    private WebUpdate? _found;

    private static readonly string? Address = typeof(WebUpdater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateList")?.Value;

    /// <summary>True for the program in the setup file, false for a copy that is built from the source.</summary>
    public static bool IsFromSetup => !string.IsNullOrEmpty(Address);

    /// <summary>Null when this copy wasn't installed with the setup file.</summary>
    public static WebUpdater? Create()
    {
        var address = Address;
        return string.IsNullOrEmpty(address) ? null
            : new WebUpdater(new Uri(address), ThreeParts(typeof(WebUpdater).Assembly.GetName().Version!), new HttpClient { Timeout = TimeSpan.FromMinutes(15) }, Path.Combine(AppPaths.Folder, "Update"), UpdateList.TrustedKey());
    }

    public async Task<IReadOnlyList<string>> CheckAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var answer = await http.GetAsync(list, limit.Token);
        // Nothing has been released there yet.
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound) return [];
        if (!answer.IsSuccessStatusCode) throw new RuleException($"The list of updates isn't on {list.Host} right now.");
        var text = await answer.Content.ReadAsStringAsync(limit.Token);
        // Install-RCM.ps1 uses the same file.
        var file = folder + "-sequence.txt";
        var before = File.Exists(file) && long.TryParse(File.ReadAllText(file), out var saved) ? saved : 0;
        var seen = before;
        _found = UpdateList.Read(text, list, current, key, ref seen);
        if (seen != before) File.WriteAllText(file, seen.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return _found?.Changes ?? [];
    }

    public async Task<string> InstallAsync()
    {
        if (_found is not { } update) throw new InvalidOperationException("Check for updates first.");
        Directory.CreateDirectory(folder);
        var setup = Path.Combine(folder, $"RCM-Setup-{update.Version}.exe");
        try
        {
            await DownloadAsync(update.Address, setup);
            // Held open for reading from here on, so nobody can replace the file between the check and the start.
            using var held = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (held.Length != update.Size || !Convert.ToHexString(await SHA256.HashDataAsync(held)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new RuleException("The update wasn't downloaded correctly. Try again.");
            if (!await Task.Run(() => FileSignature.IsUnsigned(setup) || FileSignature.SignedBy(setup) == Publisher)) throw new RuleException($"The update isn't signed by {Publisher}, so RCM doesn't install it.");
            // The file must also say that it is this version.
            if (FileVersionInfo.GetVersionInfo(setup).ProductVersion?.Trim() != update.Version) throw new RuleException("The update is another version than the website says, so RCM doesn't install it.");

            Process? started;
            try { started = Process.Start(new ProcessStartInfo(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false }); }
            catch (System.ComponentModel.Win32Exception e) { throw new RuleException($"Windows didn't let the update start: {e.Message} If your company blocks unknown programs, ask IT to allow RCM."); }
            using var process = started ?? throw new RuleException("The update couldn't be started.");
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(10));
            var program = Path.Combine(AppPaths.Folder, "App", update.Version, "RemoteConnectManager.exe");
            return process.ExitCode == 0 && File.Exists(program) ? program : throw new RuleException("The new version wasn't installed.");
        }
        finally { try { File.Delete(setup); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Replaced next time. */ } }
    }

    private async Task DownloadAsync(Uri address, string file)
    {
        using var answer = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead);
        if (!answer.IsSuccessStatusCode) throw new RuleException("The update can't be downloaded right now.");
        await using var from = await answer.Content.ReadAsStreamAsync();
        await using var to = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        var part = new byte[81920];
        long total = 0;
        for (int read; (read = await from.ReadAsync(part)) > 0;)
        {
            if ((total += read) > Largest) throw new RuleException("The update is larger than expected, so RCM stopped.");
            await to.WriteAsync(part.AsMemory(0, read));
        }
    }

    private static Version ThreeParts(Version v) => new(v.Major, v.Minor, v.Build);
}
