using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Threading;
using Rcm.Core;

namespace Rcm.App.Sessions;

internal sealed class RdpSession : Session
{
    private readonly WindowsFormsHost _host = new() { Background = Brushes.Black };
    private readonly RdpControl _rdp = new() { Dock = System.Windows.Forms.DockStyle.Fill };
    private readonly DispatcherTimer _resize = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private const int QuickTries = 10, MaxTries = 40;
    private (int Width, int Height) _remote; // What the server has.
    private (int Width, int Height, uint Scale) _asked;
    private ScreenSize? _fixed;
    private int _tries;
    private bool _closed;
    private TaskCompletionSource? _disconnected;
    private static readonly List<Task> Disconnecting = [], Closing = [];
    private static readonly TimeSpan GraphicsTime = TimeSpan.FromSeconds(30);
    internal static TimeSpan Patience = TimeSpan.FromSeconds(10);

    public RdpSession(Server server, Account account) : base(server, account)
    {
        _host.Child = _rdp;
        Children.Insert(0, _host);
        _rdp.Connected += () => Dispatcher.BeginInvoke(() =>
        {
            // From here the server can show something the user must answer, so its screen is shown.
            if (!_closed && !HasEnded) { SetStage("Signing in"); _host.Visibility = Visibility.Visible; }
            FollowWindow();
        });
        _rdp.SignedIn += () => Dispatcher.Invoke(() => { SetConnected(); FollowWindow(); });
        _rdp.RemoteResized += (width, height) => Dispatcher.BeginInvoke(() => { _remote = (width, height); SetSize($"{width} × {height}"); ApplySize(); });
        _rdp.Ended += text => Dispatcher.Invoke(() => { if (!_closed) SetEnded(text); _disconnected?.TrySetResult(); });
        _resize.Tick += (_, _) => { _resize.Stop(); ApplySize(); };
        SizeChanged += (_, _) => { FitScreen(); Restart(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Restart(); };
    }

    protected override UIElement Screen => _host;
    internal RdpControl Control => _rdp;

    public override async Task StartAsync(SignIn signIn, Secret secret)
    {
        Show($"Connecting to {Server.Name}…");
        // The control needs a window of its own before it can be set up.
        _host.Visibility = Visibility.Visible;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        _rdp.CreateControl();
        _asked = Measure();
        _remote = (_asked.Width, _asked.Height);
        _rdp.Configure(Server, signIn, _asked.Width, _asked.Height, _asked.Scale);
        // Ask once more when the desktop is ready, because a server can miss the scale during the sign-in.
        if (_asked.Scale != 100) _asked.Scale = 0;
        SetSize($"{_asked.Width} × {_asked.Height}");
        _rdp.Connect(signIn.UseEntra ? null : secret.Password);
        SetStage("Contacting the server");
        // Shows the message behind it until the server answers.
        if (!IsConnected) _host.Visibility = Visibility.Hidden;
    }

    public override void SetScreenSize(ScreenSize? size)
    {
        if (_fixed == size) return;
        _fixed = size;
        FitScreen();
        Restart();
    }

    /// <summary>A fixed size keeps its shape, as large as the window allows.</summary>
    private void FitScreen()
    {
        var (width, height) = _fixed?.Fit(ActualWidth, ActualHeight) ?? (double.NaN, double.NaN);
        (_host.Width, _host.Height) = (width, height);
    }

    private (int, int, uint) Measure()
    {
        // The picture is fitted to the window, and the text with it.
        if (_fixed is not null) return (_fixed.Width & ~1, _fixed.Height, 100);
        var dpi = VisualTreeHelper.GetDpi(this);
        // RDP needs an even width between 200 and 8192.
        var width = Math.Clamp((int)(ActualWidth * dpi.DpiScaleX), 200, 8192) & ~1;
        var height = Math.Clamp((int)(ActualHeight * dpi.DpiScaleY), 200, 8192);
        return (width, height, (uint)Math.Clamp((int)Math.Round(dpi.DpiScaleX * 100), 100, 500));
    }

    private void Restart() { _tries = 0; _resize.Stop(); _resize.Interval = TimeSpan.FromMilliseconds(400); _resize.Start(); }

    private void FollowWindow() { _tries = 0; ApplySize(); }

    /// <summary>
    /// A server ignores or refuses a new size until the desktop is ready, so ask again until it has it.
    /// Meanwhile the picture is stretched, so it always fills the window.
    /// </summary>
    private void ApplySize()
    {
        if (_closed || !_rdp.IsConnected || !IsVisible || ActualWidth < 200 || ActualHeight < 200) return;
        (int Width, int Height, uint Scale) wanted = Measure();
        var fits = _remote == (wanted.Width, wanted.Height);
        _rdp.Stretch(!fits || _fixed is not null);
        if (fits && _asked.Scale == wanted.Scale) return;
        // Before the sign-in is complete the picture is only stretched. SignedIn starts this again.
        if (!IsConnected || _tries >= MaxTries) return;
        _tries++;
        var accepted = _rdp.TryResizeRemote(wanted.Width, wanted.Height, wanted.Scale);
        if (accepted) _asked = wanted;
        else if (_tries == QuickTries) { _rdp.ReconnectWithSize(wanted.Width, wanted.Height); return; }
        _resize.Stop();
        // A slow server gets more time.
        _resize.Interval = TimeSpan.FromMilliseconds(_tries < QuickTries ? 400 : 3000);
        _resize.Start();
    }

    public override void FocusSession() { if (IsConnected) _rdp.Focus(); }

    public override void Close()
    {
        if (_closed) return;
        _closed = true;
        _resize.Stop();
        // Out of the window, which may close before the control is finished. It stays alive, hidden.
        Children.Remove(_host);
        Disconnecting.RemoveAll(t => t.IsCompleted);
        Closing.RemoveAll(t => t.IsCompleted);
        var disconnected = DisconnectAsync();
        Disconnecting.Add(disconnected);
        Closing.Add(DestroyAsync(disconnected));
    }

    /// <summary>If the control never says that it is disconnected, it is left alone, outside the window, where nothing can be typed into it.</summary>
    private async Task DisconnectAsync()
    {
        // The rest must not run inside the control's own event.
        _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var waits = false;
        try { waits = _rdp.Disconnect(); } catch (System.Runtime.InteropServices.COMException) { /* Already disconnected. */ }
        if (waits && await Task.WhenAny(_disconnected.Task, Task.Delay(Patience)) != _disconnected.Task)
        {
            Tell($"The session may still be open on {Server.Name}, because it hasn't confirmed that it is disconnected");
            await _disconnected.Task;
            Tell($"{Server.Name} is disconnected");
        }
    }

    /// <summary>
    /// A fault in Windows' control (mstscax 10.0.26100): it closes its graphics channel on a thread of its own after it has said that it is
    /// disconnected. If it is destroyed meanwhile, two of its threads can wait for each other, and all of RCM freezes. There is no event for
    /// the graphics channel, so give it plenty of time. Seen in 5 of 21 sessions that were destroyed at once.
    /// </summary>
    private async Task DestroyAsync(Task disconnected)
    {
        await disconnected;
        await Task.Delay(GraphicsTime);
        _host.Child = null;
        _rdp.Dispose();
        _host.Dispose();
    }

    /// <summary>Waits until all closed sessions are gone. False when it took too long.</summary>
    internal static Task<bool> WaitForClosedAsync(TimeSpan most) => WaitAsync(Closing, most);

    /// <summary>Waits until the servers have let go of all closed sessions. False when it took too long.</summary>
    internal static Task<bool> WaitForDisconnectedAsync(TimeSpan most) => WaitAsync(Disconnecting, most);

    private static async Task<bool> WaitAsync(List<Task> tasks, TimeSpan most)
    {
        var all = Task.WhenAll(tasks.ToArray());
        return await Task.WhenAny(all, Task.Delay(most)) == all;
    }
}
