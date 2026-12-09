using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class DashboardPage : UserControl
{
    public DashboardPage() => InitializeComponent();

    /// <summary>Clicking a card (not its refresh button) opens that host.</summary>
    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindButton(d)) return;
        if (sender is FrameworkElement { DataContext: DashboardRow row } && DataContext is DashboardViewModel vm)
            vm.OpenCommand.Execute(row);
    }

    private static bool FindButton(DependencyObject? d)
    {
        while (d is not null and not Border { Name: "Card" })
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase) return true;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }
}