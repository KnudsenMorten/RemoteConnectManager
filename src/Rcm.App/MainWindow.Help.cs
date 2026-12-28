using System.Threading.Tasks;
using System.Windows;

namespace Rcm.App;

public partial class MainWindow
{
    private HelpWindow? _help;

    private void SetUpHelp()
    {
        SupportText.Text = Contact.Support;
        EmptySupportText.Text = Contact.Support;
        NewBadge.Visibility = HelpWindow.HasUnread() ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Opens on What's new while there is something new to read.</summary>
    internal async Task<HelpWindow> OpenHelpAsync()
    {
        var unread = NewBadge.Visibility == Visibility.Visible;
        if (_help is null)
        {
            _help = new HelpWindow(this);
            _help.Closed += (_, _) => _help = null;
        }
        var help = _help;
        await help.OpenAsync(unread ? "whats-new" : "docs");
        if (unread && !App.IsAutomaticCheck) HelpWindow.MarkRead();
        NewBadge.Visibility = Visibility.Collapsed;
        return help;
    }

    private async void OnHelp(object sender, RoutedEventArgs e) => await TryAsync(OpenHelpAsync);
    private void OnSupport(object sender, RoutedEventArgs e) => Contact.Open(Contact.SupportLink);
    private void OnWebsite(object sender, RoutedEventArgs e) => Contact.Open(Contact.Website);
}
