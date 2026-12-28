using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Rcm.Keeper;

namespace Rcm.App;

/// <summary>The unlock screen. Shows one question at a time.</summary>
internal sealed class UnlockPanel : Border, ISignInPrompts
{
    private readonly StackPanel _content = new() { Width = 400 };

    /// <summary>Shown above the title while a new PC is set up.</summary>
    public string Step { get; set; } = "";

    public UnlockPanel()
    {
        Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF8));
        var card = new Border
        {
            Background = Brushes.White, Padding = new Thickness(32), CornerRadius = new CornerRadius(8),
            BorderBrush = (Brush)Application.Current.FindResource("Line"), BorderThickness = new Thickness(1),
            Child = _content
        };
        Child = new StackPanel { Width = 466, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { card, About() } };
    }

    /// <summary>What RCM is and who to ask. Only say here what README.md says too.</summary>
    private static StackPanel About()
    {
        var quiet = (Brush)Application.Current.FindResource("Quiet");
        var about = new StackPanel { Margin = new Thickness(32, 22, 32, 0) };
        void Add(string text, bool bold = false) => about.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, bold ? 0 : 5, 0, 0), LineHeight = 19,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = bold ? (Brush)Application.Current.FindResource("Ink") : quiet
        });
        Add("Secure connections to your servers", true);
        Add("✓  Servers, accounts and passwords are in Keeper, not in a database");
        Add("✓  No passwords on this PC unless you turn on Work offline");
        Add("✓  Locks after 15 minutes without use, and when Windows locks");

        var mail = new Hyperlink(new Run(Contact.Support));
        mail.Click += (_, _) => Contact.Open(Contact.SupportLink);
        about.Children.Add(new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Foreground = quiet, Margin = new Thickness(0, 16, 0, 0), Inlines = { new Run($"RCM {Edition.Name}, {MainWindow.VersionText.ToLowerInvariant()}   ·   From Invardia\nSupport: "), mail } });
        return about;
    }

    public void Log(string what, string detail) => SessionLog.Write(what, null, null, detail);

    public void ShowProgress(string text)
    {
        Clear();
        AddTitle("Unlock Remote Connect Manager");
        AddText(text);
        _content.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 14, 0, 0), BorderThickness = new Thickness(0) });
    }

    public Task<PromptAnswer> AskAsync(Prompt prompt, CancellationToken cancellation) => AskAsync(prompt, "", cancellation);

    public Task<PromptAnswer> AskAsync(Prompt prompt, string text, CancellationToken cancellation)
    {
        // Continuations must not run inside Keeper's callback, which cancels the question.
        var answer = new TaskCompletionSource<PromptAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellation.Register(() => answer.TrySetCanceled(cancellation));
        Clear();
        AddTitle(prompt.Title);
        AddText(prompt.Message);

        Control? input = null;
        if (prompt.AskText)
        {
            input = prompt.IsPassword ? new PasswordBox() : new TextBox { Text = text };
            input.Margin = new Thickness(0, 14, 0, 0);
            System.Windows.Automation.AutomationProperties.SetName(input, prompt.Title);
            _content.Children.Add(input);
        }
        string Text() => input switch { PasswordBox p => p.Password, TextBox t => t.Text.Trim(), _ => "" };
        for (var i = 0; i < prompt.Buttons.Length; i++)
        {
            var index = i;
            var button = new Button { Content = prompt.Buttons[i], MinHeight = 40, Margin = new Thickness(0, i == 0 ? 16 : 8, 0, 0), IsDefault = i == 0 };
            if (i == 0) button.Style = (Style)Application.Current.FindResource("Primary");
            button.Click += (_, _) => answer.TrySetResult(new PromptAnswer(index, Text()));
            _content.Children.Add(button);
        }
        if (input is not null) Dispatcher.BeginInvoke(() => { input.Focus(); Keyboard.Focus(input); });
        return answer.Task;
    }

    private void Clear()
    {
        _content.Children.Clear();
        _content.Children.Add(new Image { Source = (ImageSource)Application.Current.FindResource("Logo"), Height = 56, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 18) });
    }

    private void AddTitle(string text)
    {
        if (Step != "") _content.Children.Add(new TextBlock { Text = "Set up RCM   ·   " + Step, FontSize = 12, Foreground = (Brush)Application.Current.FindResource("Quiet"), Margin = new Thickness(0, 0, 0, 4) });
        _content.Children.Add(new TextBlock { Text = text, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
    }

    private void AddText(string text) => _content.Children.Add(new TextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), LineHeight = 20, Foreground = (Brush)Application.Current.FindResource("Quiet")
    });
}
