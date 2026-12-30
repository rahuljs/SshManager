using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SshManager.App.Services;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class HostsPage : UserControl
{
    private HostsViewModel? _vm;
    private ColumnDefinition HostListColumn => HostGrid.ColumnDefinitions[0];

    public HostsPage()
    {
        InitializeComponent();
        RawEditor.SyntaxHighlighting = Syntax.SshConfig;
        RawEditor.Options.AllowScrollBelowDocument = false;
        DataContextChanged += OnDataContextChanged;
        HostListSplitter.AddHandler(Thumb.DragCompletedEvent, HostListSplitter_DragCompleted, handledEventsToo: true);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.FocusSearchRequested -= OnFocusSearch;
        }
        _vm = DataContext as HostsViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.FocusSearchRequested += OnFocusSearch;
        HostListColumn.Width = _vm.HostListWidth;
        RawEditor.Text = _vm.RawText;
        ScrollSelectedHostIntoView();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        if (e.PropertyName == nameof(HostsViewModel.RawText) && RawEditor.Text != _vm.RawText)
            RawEditor.Text = _vm.RawText;
        if (e.PropertyName == nameof(HostsViewModel.HostListWidth)) HostListColumn.Width = _vm.HostListWidth;
        if (e.PropertyName == nameof(HostsViewModel.SelectedHost)) ScrollSelectedHostIntoView();
    }

    private void ScrollSelectedHostIntoView()
    {
        if (_vm?.SelectedHost is not { } selected) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_vm?.SelectedHost, selected)) HostList.ScrollIntoView(selected);
        }, DispatcherPriority.Background);
    }

    private void HostListSplitter_DragCompleted(object? sender, VectorEventArgs e)
    {
        if (_vm is not null) _vm.HostListWidth = HostListColumn.Width;
    }

    private void OnFocusSearch(object? sender, EventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void ApplyRaw_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _vm.RawText = RawEditor.Text;
        Execute(_vm.ApplyRawCommand);
    }

    private void Tabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source == Tabs && Tabs.SelectedIndex == 2 && _vm is not null
            && string.IsNullOrEmpty(_vm.EffectiveConfig))
            Execute(_vm.ResolveEffectiveCommand);
    }

    private void HostList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (row?.DataContext is HostItemViewModel) Execute(_vm?.ConnectCommand);
    }

    private void HostList_KeyDown(object? sender, KeyEventArgs e)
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
