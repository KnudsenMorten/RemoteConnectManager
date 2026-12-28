using System;
using System.IO;
using System.Text.Json;
using Rcm.Core;

namespace Rcm.App;

/// <summary>One line per event: time, server and account name. Never a password.</summary>
internal static class SessionLog
{
    private static readonly object Gate = new();

    public static void Write(string what, Server? server, Account? account, string? detail = null)
    {
        var line = JsonSerializer.Serialize(new { time = DateTimeOffset.Now, what, pc = Environment.MachineName, server = server?.Name, address = server?.Address, account = account?.Name, detail });
        try
        {
            lock (Gate)
            {
                var folder = Path.Combine(AppPaths.Folder, "Log");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"{DateTime.Now:yyyy-MM}.jsonl"), line + Environment.NewLine);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* A full disk mustn't stop the work. */ }
    }
}
