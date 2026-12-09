using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SshManager.App.ViewModels;

namespace SshManager.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(ParseConfigArg(Environment.GetCommandLineArgs()));
        DataContext = _vm;
    }

    /// <summary><c>SshManager.exe --config path</c> edits another file (handy for trying it on a copy).</summary>
    private static string? ParseConfigArg(string[] args)
    {
        int i = Array.IndexOf(args, "--config");
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CommitFocusedEdit();
            if (_vm.SaveCommand.CanExecute(null)) _vm.SaveCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Text boxes update on lost focus; push the pending value before a keyboard shortcut acts.</summary>
    private static void CommitFocusedEdit()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return;

        // An editable ComboBox focuses its inner TextBox, so check for the ComboBox first.
        if (FindParent<ComboBox>(focused) is { } combo)
            combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
        else if (focused is TextBox tb)
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var d = child; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is T match) return match;
        return null;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        CommitFocusedEdit();
        if (_vm.IsDirty &&
            MessageBox.Show("You have unsaved changes. Close without saving?", "SSH Manager",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        _vm.Dispose();
    }
}
