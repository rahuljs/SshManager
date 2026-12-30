using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class DashboardPage : UserControl
{
    public DashboardPage() => InitializeComponent();

    private void Card_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Border card) return;
        for (var source = e.Source as Visual; source is not null && source != card; source = source.GetVisualParent())
            if (source is Button) return;
        if (card.DataContext is DashboardRow row && DataContext is DashboardViewModel vm
            && vm.OpenCommand.CanExecute(row))
            vm.OpenCommand.Execute(row);
    }
}
