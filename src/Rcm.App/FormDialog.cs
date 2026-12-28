using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rcm.Core;

namespace Rcm.App;

/// <summary>A small form with Save and Cancel. Errors from the rules are shown in the form.</summary>
internal sealed class FormDialog : Window
{
    private readonly StackPanel _fields = new() { Margin = new Thickness(24, 20, 24, 0) };
    private readonly TextBlock _error = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xA3, 0x26, 0x2A)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 10, 24, 0) };
    private readonly Action _check;

    public FormDialog(Window? owner, string title, string save, Action check)
    {
        Owner = owner;
        Title = title;
        _check = check;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 860;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Background = Brushes.White;
        Foreground = (Brush)Application.Current.FindResource("Ink");
        FontSize = 13;

        var ok = new Button { Content = save, IsDefault = true, MinWidth = 90, MinHeight = 36, Style = (Style)Application.Current.FindResource("Primary") };
        ok.Click += (_, _) =>
        {
            try { _check(); DialogResult = true; }
            catch (RuleException e) { _error.Text = e.Message; }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(24, 16, 24, 20) };
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, MinHeight = 36, Margin = new Thickness(0, 0, 10, 0) });
        buttons.Children.Add(ok);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { _fields, _error, buttons } } };
    }

    public TextBox Text(string label, string value, string? note = null, bool multiline = false)
    {
        var box = new TextBox { Text = value };
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.Height = 90;
            box.FontFamily = new FontFamily("Consolas");
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        return Add(label, box, note);
    }

    public PasswordBox Password(string label, string? note = null) => Add(label, new PasswordBox(), note);

    public ComboBox Choice<T>(string label, IEnumerable<(T Value, string Text)> options, T selected, string? note = null)
    {
        var box = new ComboBox { DisplayMemberPath = "Text", SelectedValuePath = "Value" };
        foreach (var (value, text) in options) box.Items.Add(new Option<T>(value, text));
        box.SelectedItem = box.Items.Cast<Option<T>>().FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.Value, selected)) ?? box.Items[0];
        return Add(label, box, note);
    }

    public static T Chosen<T>(ComboBox box) => ((Option<T>)box.SelectedItem).Value;

    public CheckBox Check(string label, bool value)
    {
        var box = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = value, Margin = new Thickness(0, 12, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        _fields.Children.Add(box);
        return box;
    }

    public void Note(string text) => _fields.Children.Add(new TextBlock
    {
        Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Foreground = (Brush)Application.Current.FindResource("Quiet")
    });

    public void Insert(UIElement element) => _fields.Children.Add(element);

    private T Add<T>(string label, T box, string? note) where T : Control
    {
        var group = new StackPanel { Margin = new Thickness(0, _fields.Children.Count == 0 ? 0 : 12, 0, 0) };
        group.Children.Add(new Label { Content = label, Target = box, Padding = new Thickness(0, 0, 0, 5), FontWeight = FontWeights.SemiBold });
        group.Children.Add(box);
        if (note is not null) group.Children.Add(new TextBlock { Text = note, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = (Brush)Application.Current.FindResource("Quiet") });
        box.Tag = group;
        _fields.Children.Add(group);
        return box;
    }

    /// <summary>Shows or hides a field together with its label.</summary>
    public static void SetVisible(Control box, bool visible) => ((UIElement)box.Tag).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private sealed record Option<T>(T Value, string Text);
}
