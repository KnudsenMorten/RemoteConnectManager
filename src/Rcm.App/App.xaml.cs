using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Rcm.Core;

namespace Rcm.App;

public partial class App : Application
{
    internal static bool IsAutomaticCheck;

    // The uninstaller sees that RCM is open.
    private static System.Threading.Mutex? _running;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (IsAutomaticCheck) return;
        DispatcherUnhandledException += OnError;
        _running = new System.Threading.Mutex(false, "RCM.Running");
        try { WindowsSecurity.ProtectMemory(); }
        catch (Exception problem) { SessionLog.Write("memory protection failed", null, null, problem.GetType().Name); }
        var window = new MainWindow(e.Args.Contains("--demo"));
        ReadArguments(window, e.Args);
        MainWindow = window;
        window.Show();
    }

    /// <summary>Pro can set up an environment from a file.</summary>
    static partial void ReadArguments(MainWindow window, string[] arguments);

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        if (Rcm.App.MainWindow.StartAfterExit is { } program) System.Diagnostics.Process.Start(program);
        // The sessions are disconnected and Keeper is signed out. WPF would now destroy the Remote Desktop controls, which can freeze
        // (see RdpSession.DestroyAsync), so the program ends here.
        TerminateProcess(GetCurrentProcess(), (uint)e.ApplicationExitCode);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    private static void OnError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // One failed action mustn't close the other sessions.
        SessionLog.Write("error", null, null, e.Exception.GetType().Name);
        MessageBox.Show(e.Exception is RuleException ? e.Exception.Message : "Something went wrong: " + e.Exception.Message,
            "RCM", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}

internal static class AppPaths
{
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RCM");
    public static string Settings => Path.Combine(Folder, "keeper.dat");
    public static string Hello => Path.Combine(Folder, "hello.json");
    public static string Offline => Path.Combine(Folder, "offline.dat");
    public static string Display => Path.Combine(Folder, "display.json");
    public static string Favorites => Path.Combine(Folder, "favorites.json");
}
