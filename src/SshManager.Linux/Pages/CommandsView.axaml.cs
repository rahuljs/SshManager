using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class CommandsView : UserControl
{
    public CommandsView()
    {
        InitializeComponent();
        CommandBox.AddHandler(KeyDownEvent, CommandBox_KeyDown, RoutingStrategies.Tunnel);
    }

    private void CommandBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control
            && DataContext is CommandsViewModel vm && vm.RunCommand.CanExecute(null))
        {
            vm.RunCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OutputBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        // Wait for the new text to be measured before following its last line.
        Dispatcher.UIThread.Post(() =>
        {
            OutputBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToEnd();
        }, DispatcherPriority.Background);
    }
}
