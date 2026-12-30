using Avalonia.Interactivity;
using Avalonia.Controls;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class KeysPage : UserControl
{
    public KeysPage() => InitializeComponent();

    private async void Page_Loaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is KeysViewModel vm) await vm.EnsureLoadedAsync();
    }
}
