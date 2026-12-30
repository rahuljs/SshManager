using System.ComponentModel;
using Avalonia.Interactivity;
using Avalonia.Controls;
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
        Viewer.Options.AllowScrollBelowDocument = false;
        Viewer.Options.EnableEmailHyperlinks = false;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as LogsViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
        ShowText();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogsViewModel.Text)) ShowText();
    }

    // Mirror the editor text and scroll to the newest lines.
    private void ShowText()
    {
        var text = _vm?.Text ?? "";
        if (Viewer.Text == text) return;
        Viewer.Text = text;
        Viewer.ScrollToEnd();
    }
}
