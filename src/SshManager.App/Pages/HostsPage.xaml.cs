using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class HostsPage : UserControl
{
    private static IHighlightingDefinition? _highlighting;
    private HostsViewModel? _vm;

    public HostsPage()
    {
        InitializeComponent();
        RawEditor.SyntaxHighlighting = Highlighting;
        DataContextChanged += OnDataContextChanged;
    }

    private static IHighlightingDefinition? Highlighting
    {
        get
        {
            if (_highlighting is not null) return _highlighting;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SshManager.App.Assets.SshConfig.xshd");
            if (stream is null) return null;
            using var reader = XmlReader.Create(stream);
            _highlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            return _highlighting;
        }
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
