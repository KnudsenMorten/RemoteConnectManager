using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Rcm.App.Sessions;
using Rcm.Core;

namespace Rcm.App;

/// <summary>More room for the remote screen: its size, the list that hides itself, full screen, and how far a connection is.</summary>
public partial class MainWindow
{
    private readonly DisplayChoices _display;
    private readonly DispatcherTimer _second = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private double _listWidth = 280;
    private bool _fullScreen;
    private WindowState _before;

    private void SetUpView()
    {
        _second.Tick += (_, _) => ShowStage();
        _leave.Tick += (_, _) => { if (!ListInUse) CloseList(); };
        Search.GotKeyboardFocus += (_, _) => PeekList();
        LocationChanged += (_, _) => CloseList();
        SizeChanged += (_, _) => CloseList();
        Deactivated += (_, _) => CloseList();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control) { ToggleList(); e.Handled = true; }
            else if (e.Key == Key.F11 && (_fullScreen || _active is not null)) { SetFullScreen(!_fullScreen); e.Handled = true; }
        };
        ApplyList();
    }

    // ---- The list ---------------------------------------------------------------------------

    internal bool ListIsHidden => _display.HideList || _fullScreen;
    internal bool ListIsOpen => ListPopup.IsOpen;
    private bool ListInUse => Side.IsMouseOver || ListEdge.IsMouseOver || Search.IsKeyboardFocused || _menu is { IsOpen: true };

    private void OnToggleList(object sender, RoutedEventArgs e) => ToggleList();
    private void OnListEdge(object sender, RoutedEventArgs e) => PeekList();

    internal void ToggleList()
    {
        _display.SetHideList(!_display.HideList);
        ApplyList();
    }

    /// <summary>The remote screen is a native window and covers everything in this one, so the list opens in a window of its own above it.</summary>
    private void ApplyList()
    {
        CloseList();
        var hidden = ListIsHidden;
        if (hidden && Side.Parent == Columns)
        {
            if (ListColumn.ActualWidth > 0) _listWidth = ListColumn.ActualWidth;
            Columns.Children.Remove(Side);
            ListFrame.Child = Side;
        }
        else if (!hidden && Side.Parent == ListFrame)
        {
            ListFrame.Child = null;
            Columns.Children.Add(Side);
        }
        ListColumn.MinWidth = hidden ? 0 : 200;
        ListColumn.Width = new GridLength(hidden ? 14 : _listWidth);
        Splitter.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ListEdge.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
        ListButton.ToolTip = _display.HideList ? "Keep the list open (Ctrl+B)" : "Hide the list until you point at the left edge (Ctrl+B)";
    }

    internal void PeekList()
    {
        if (!ListIsHidden || _store is null || Lock.Visibility == Visibility.Visible) return;
        ListFrame.Width = _listWidth;
        ListFrame.Height = Columns.ActualHeight;
        ListPopup.IsOpen = true;
        _leave.Start();
    }

    private void CloseList()
    {
        _leave.Stop();
        ListPopup.IsOpen = false;
    }

    // ---- Full screen ------------------------------------------------------------------------

    private void OnFullScreen(object sender, RoutedEventArgs e) => SetFullScreen(!_fullScreen);

    internal void SetFullScreen(bool on)
    {
        if (_fullScreen == on) return;
        _fullScreen = on;
        TopBar.Visibility = BottomBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        FullScreenButton.Content = on ? "Exit full screen" : "Full screen";
        if (on)
        {
            _before = WindowState;
            // A window that is already maximized would stop at the taskbar.
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _before;
        }
        ApplyList();
        _active?.Session.FocusSession();
    }

    // ---- The size of the remote screen ------------------------------------------------------

    private void OnScreenSize(object sender, RoutedEventArgs e) { if (_active?.Session.Server is { } server) OpenMenu(ScreenSizeMenu(server)); }

    internal ContextMenu ScreenSizeMenu(Server server)
    {
        var chosen = _display.For(server);
        var menu = new ContextMenu();
        void Add(ItemsControl to, ScreenSize? size, bool all)
        {
            var item = Item(size?.ToString() ?? "Follow the window", () =>
            {
                if (all) _display.ChooseForAll(size); else _display.Choose(server, size);
                foreach (var tab in _tabs) tab.Session.SetScreenSize(_display.For(tab.Session.Server));
                UpdateSessionBar();
                return System.Threading.Tasks.Task.CompletedTask;
            });
            item.IsChecked = !all && size == chosen;
            to.Items.Add(item);
        }
        var everywhere = new MenuItem { Header = "For all servers" };
        foreach (var size in ScreenSize.Common.Prepend<ScreenSize?>(null)) { Add(menu, size, false); Add(everywhere, size, true); }
        menu.Items.Add(new Separator());
        menu.Items.Add(everywhere);
        return menu;
    }

    // ---- How far a connection is ------------------------------------------------------------

    private void ShowStage()
    {
        var session = _active?.Session;
        var busy = session is { IsConnected: false, HasEnded: false };
        StageView.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy) StageText.Text = $"{session!.Stage}…  {(int)(DateTime.UtcNow - session.StartedAt).TotalSeconds} s";
        _second.IsEnabled = busy;
    }
}
