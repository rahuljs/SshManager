using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SshManager.App.Services;
using SshManager.App.ViewModels;

namespace SshManager.App.Pages;

public partial class LogsView : UserControl
{
    private LogsViewModel? _vm;

    public LogsView()
    {
        InitializeComponent();
        Viewer.SyntaxHighlighting = Syntax.Log;
        Viewer.Options.EnableHyperlinks = false;
        Viewer.Options.EnableEmailHyperlinks = false;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = e.NewValue as LogsViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
        ShowText();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogsViewModel.Text)) ShowText();
    }

    // AvalonEdit's Text is not bindable: mirror it, and jump to the newest lines (the end).
    private void ShowText()
    {
        var text = _vm?.Text ?? "";
        if (Viewer.Text == text) return;
        Viewer.Text = text;
        Viewer.ScrollToEnd();
    }
}
