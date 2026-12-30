using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshManager.App.Services;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class HostsPage : UserControl
{
    private HostsViewModel? _vm;

    public HostsPage()
    {
        InitializeComponent();
        RawEditor.SyntaxHighlighting = Syntax.SshConfig;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.FocusSearchRequested -= OnFocusSearch;
        }
        _vm = e.NewValue as HostsViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.FocusSearchRequested += OnFocusSearch;
        RawEditor.Text = _vm.RawText;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // AvalonEdit's Text is not bindable; mirror it by hand (one way: VM -> editor).
        if (e.PropertyName == nameof(HostsViewModel.RawText) && _vm is not null && RawEditor.Text != _vm.RawText)
            RawEditor.Text = _vm.RawText;

        if (e.PropertyName == nameof(HostsViewModel.SelectedHost) && _vm?.SelectedHost is { } selected)
            Dispatcher.BeginInvoke(() => HostList.ScrollIntoView(selected), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnFocusSearch(object? sender, EventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.DataContext = _vm;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void ApplyRaw_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _vm.RawText = RawEditor.Text;
        if (_vm.ApplyRawCommand.CanExecute(null)) _vm.ApplyRawCommand.Execute(null);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Resolve the effective config automatically the first time its tab is opened.
        if (e.OriginalSource == Tabs && Tabs.SelectedIndex == 2 && _vm is not null
            && string.IsNullOrEmpty(_vm.EffectiveConfig) && _vm.ResolveEffectiveCommand.CanExecute(null))
            _vm.ResolveEffectiveCommand.Execute(null);
    }

    private void HostList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(HostList, d) is ListBoxItem)
            Execute(_vm?.ConnectCommand);
    }

    private void HostList_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter: Execute(_vm?.ConnectCommand); e.Handled = true; break;
            case Key.Delete: Execute(_vm?.DeleteHostCommand); e.Handled = true; break;
        }
    }

    private static void Execute(ICommand? command)
    {
        if (command?.CanExecute(null) == true) command.Execute(null);
    }
}
