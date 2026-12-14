using System.Windows.Controls;
using System.Windows.Input;
using SshManager.App.ViewModels;
using SshManager.Core.Remote;

namespace SshManager.App.Pages;

public partial class SitesPage : UserControl
{
    public SitesPage() => InitializeComponent();

    private FolderBrowserViewModel? Browser => (DataContext as SitesViewModel)?.Browser;

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Browser is not { } b) return;
        b.GoCommand.Execute(null);
        e.Handled = true;
    }

    private void Entries_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListView { SelectedItem: RemoteFileEntry entry } && Browser is { } b) b.OpenEntryCommand.Execute(entry);
    }

    private void Entries_KeyDown(object sender, KeyEventArgs e)
    {
        if (Browser is not { } b) return;
        if (e.Key == Key.Enter && sender is ListView { SelectedItem: RemoteFileEntry entry }) { b.OpenEntryCommand.Execute(entry); e.Handled = true; }
        else if (e.Key == Key.Back) { b.UpCommand.Execute(null); e.Handled = true; }
    }
}
