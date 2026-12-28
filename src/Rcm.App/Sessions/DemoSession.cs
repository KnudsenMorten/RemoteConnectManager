using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rcm.Core;

namespace Rcm.App.Sessions;

/// <summary>Stands in for a server in demo mode. Connects to nothing.</summary>
internal sealed class DemoSession : Session
{
    private readonly Border _screen = new() { Background = new SolidColorBrush(Color.FromRgb(0x24, 0x48, 0x6B)) };

    public DemoSession(Server server, Account account) : base(server, account)
    {
        _screen.Child = new TextBlock { Text = $"Demo of {server.Name}", Foreground = Brushes.White, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Children.Insert(0, _screen);
        SizeChanged += (_, _) => SetSize($"{(int)ActualWidth} × {(int)ActualHeight}");
    }

    protected override UIElement Screen => _screen;
    public override Task StartAsync(SignIn signIn, Secret secret) { SetConnected(); return Task.CompletedTask; }
    public override void Close() { }
}
