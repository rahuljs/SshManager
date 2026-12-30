using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SshManager.App.ViewModels;
using SshManager.Core.Remote;

namespace SshManager.App.Pages;

public partial class SitesPage : UserControl
{
    public SitesPage() => InitializeComponent();

    private FolderBrowserViewModel? Browser => (DataContext as SitesViewModel)?.Browser;

    private void PathBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Browser is not { } browser) return;
        if (browser.GoCommand.CanExecute(null)) browser.GoCommand.Execute(null);
        e.Handled = true;
    }

    private void Entries_DoubleTapped(object? sender, TappedEventArgs e)
    {
        var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (row?.DataContext is RemoteFileEntry entry && Browser is { } browser
            && browser.OpenEntryCommand.CanExecute(entry))
            browser.OpenEntryCommand.Execute(entry);
    }

    private void Entries_KeyDown(object? sender, KeyEventArgs e)
    {
        if (Browser is not { } browser) return;
        if (e.Key == Key.Enter && sender is ListBox { SelectedItem: RemoteFileEntry entry })
        {
            if (browser.OpenEntryCommand.CanExecute(entry)) browser.OpenEntryCommand.Execute(entry);
            e.Handled = true;
        }
        else if (e.Key == Key.Back)
        {
            if (browser.UpCommand.CanExecute(null)) browser.UpCommand.Execute(null);
            e.Handled = true;
        }
    }
}
