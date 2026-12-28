using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rcm.Core;

namespace Rcm.App.Sessions;

/// <summary>One tab: the remote screen, and a message when it isn't connected.</summary>
internal abstract class Session : Grid
{
    private readonly TextBlock _message = new() { Foreground = Brushes.White, FontSize = 15, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, TextAlignment = TextAlignment.Center };
    private readonly StackPanel _panel = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    protected Session(Server server, Account account)
    {
        Server = server;
        Account = account;
        Background = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2F));
        _panel.Children.Add(_message);
        Children.Add(_panel);
    }

    public Server Server { get; }
    public Account Account { get; }
    public string Size { get; private set; } = "";
    public bool IsConnected { get; private set; }
    public bool HasEnded { get; private set; }

    /// <summary>What a connection is waiting for, and since when it runs.</summary>
    public string Stage { get; private set; } = "Connecting";
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    internal string Message => _message.Text;
    public event Action? Changed;

    /// <summary>Something to tell the user after the tab is closed.</summary>
    public event Action<string>? Notice;
    protected void Tell(string text) => Notice?.Invoke(text);

    /// <summary>Raised once per connection, for the log.</summary>
    public event Action<string>? Event;

    /// <summary>Starts the connection. The secret is used once and not kept.</summary>
    public abstract Task StartAsync(SignIn signIn, Secret secret);
    public abstract void Close();
    public virtual void FocusSession() { }

    /// <summary>Null means that the remote screen follows the window. Only for Remote Desktop.</summary>
    public virtual void SetScreenSize(ScreenSize? size) { }

    protected abstract UIElement? Screen { get; }

    protected void Show(string message)
    {
        _message.Text = message;
        _panel.Visibility = Visibility.Visible;
        // The remote screen is a native window and would cover the message.
        if (Screen is not null) Screen.Visibility = Visibility.Hidden;
    }

    protected void SetConnected()
    {
        if (IsConnected) return;
        IsConnected = true;
        _panel.Visibility = Visibility.Collapsed;
        if (Screen is not null) Screen.Visibility = Visibility.Visible;
        Event?.Invoke("connected");
        Changed?.Invoke();
    }

    protected void SetEnded(string message)
    {
        if (IsConnected) Event?.Invoke("disconnected");
        else Event?.Invoke("not connected");
        IsConnected = false;
        HasEnded = true;
        Show(message);
        Changed?.Invoke();
    }

    protected void SetStage(string stage) { if (IsConnected || HasEnded) return; Stage = stage; Changed?.Invoke(); }

    protected void SetSize(string size) { Size = size; Changed?.Invoke(); }
}
