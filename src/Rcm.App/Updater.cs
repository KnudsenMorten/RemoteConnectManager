using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Rcm.Core;

namespace Rcm.App;

internal interface IUpdater
{
    /// <summary>Returns what has changed since this version, newest first. Empty when this is the newest.</summary>
    Task<IReadOnlyList<string>> CheckAsync();

    /// <summary>Installs the version that CheckAsync found, beside the running one. Returns its program file.</summary>
    Task<string> InstallAsync();
}

/// <summary>
/// Finds and installs new versions from the Git clone RCM was built from, with the Git sign-in already on the PC.
/// For Pro, the branch "release" is moved by the build on GitHub, and only when every check has passed.
/// Community is published to "main", also only after every check.
/// </summary>
internal sealed class Updater(string folder, string commit, string? branch = null) : IUpdater
{
    private readonly string _branch = branch ?? (Edition.IsPro ? "release" : "main");
    private string Release => "refs/remotes/origin/" + _branch;
    private string _found = "";

    public static string BuiltFrom { get; } =
        typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+').ElementAtOrDefault(1) ?? "";

    /// <summary>Null when this copy wasn't built from a clone on this PC.</summary>
    public static Updater? Create()
    {
        var folder = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SourceFolder")?.Value;
        return folder is not null && BuiltFrom != "" && Path.Exists(Path.Combine(folder, ".git")) && File.Exists(Path.Combine(folder, "install.ps1"))
            ? new Updater(Path.GetFullPath(folder), BuiltFrom) : null;
    }

    public async Task<IReadOnlyList<string>> CheckAsync()
    {
        await GitAsync("fetch", "--quiet", "--no-tags", "origin", $"+refs/heads/{_branch}:{Release}");
        _found = (await GitAsync("rev-parse", "--verify", Release)).Trim();
        var changes = await GitAsync("log", "--no-merges", "--format=%s", $"{commit}..{_found}");
        return changes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<string> InstallAsync()
    {
        if (_found == "") throw new InvalidOperationException("Check for updates first.");
        await GitAsync("merge", "--ff-only", "--quiet", _found);
        if ((await GitAsync("rev-parse", "HEAD")).Trim() != _found)
            throw new RuleException($"The folder {folder} has changes of its own, so RCM can't update from it.");
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var output = await RunAsync(shell, TimeSpan.FromMinutes(15), "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(folder, "install.ps1"), "-NoStart");
        var program = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("INSTALLED ", StringComparison.Ordinal))?[10..];
        return program is not null && File.Exists(program) ? program : throw new RuleException("The new version wasn't installed.");
    }

    private Task<string> GitAsync(params string[] arguments) => RunAsync(FindOnPath("git.exe"), TimeSpan.FromMinutes(2), arguments);

    // Never from the current folder, where someone else could have placed a file.
    private static string FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified).Select(p => Path.Combine(p, name)).FirstOrDefault(File.Exists)
        ?? throw new RuleException("Git isn't installed on this PC, so RCM can't look for updates.");

    private async Task<string> RunAsync(string program, TimeSpan limit, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // A check in the background must not open a sign-in window.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "never";
        using var process = Process.Start(start) ?? throw new Win32Exception();
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode == 0) return await output;
            var text = (await errors).Trim();
            if (text == "") text = (await output).Trim();
            throw new RuleException(text.Length > 900 ? "…" + text[^900..] : text);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { /* It has just ended. */ }
            throw new RuleException("The update took too long and was stopped.");
        }
    }
}
