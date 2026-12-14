using System.Windows.Controls;
using System.Windows.Input;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class CommandsView : UserControl
{
    public CommandsView() => InitializeComponent();

    private void CommandBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && DataContext is CommandsViewModel vm && vm.RunCommand.CanExecute(null))
        {
            vm.RunCommand.Execute(null);
            e.Handled = true;
        }
    }

    // Follow new output like a terminal.
    private void OutputBox_TextChanged(object sender, TextChangedEventArgs e) => OutputBox.ScrollToEnd();
}
