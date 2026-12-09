using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SshManager.App.Pages;
using SshManager.App.Services;
using SshManager.App.ViewModels;
using SshManager.Core.State;
using Wpf.Ui.Controls;

namespace SshManager.App;

public partial class MainWindow : FluentWindow
{
    private readonly ShellViewModel _vm;

    public MainWindow(StartupOptions options)
    {
        InitializeComponent();
        _vm = new ShellViewModel(options, theme => ThemeService.Apply(theme, this));
        DataContext = _vm;

        RestorePlacement(_vm.State.Window);
        Loaded += (_, _) => ThemeService.Apply(_vm.State.Settings.Theme, this);
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsPaletteOpen) && _vm.IsPaletteOpen)
                Dispatcher.BeginInvoke(() => PaletteBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        };
    }

    public ShellViewModel ViewModel => _vm;

    // ---------- keyboard ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (_vm.IsPaletteOpen)
        {
            if (key == Key.Escape) { _vm.ClosePalette(); e.Handled = true; }
            return;
        }

        bool inTextEditor = IsTextInput(Keyboard.FocusedElement as DependencyObject);

        switch (key)
        {
            case Key.S when ctrl:
                CommitFocusedEdit();
                Execute(_vm.SaveCommand);
                break;
            case Key.Z when ctrl && !inTextEditor:
                Execute(_vm.UndoCommand);
                break;
            case Key.Y when ctrl && !inTextEditor:
                Execute(_vm.RedoCommand);
                break;
            case Key.K when ctrl:
                CommitFocusedEdit();
                _vm.OpenPalette();
                break;
            case Key.N when ctrl:
                CommitFocusedEdit();
                _vm.ShowHosts();
                Execute(_vm.Hosts.NewHostCommand);
                break;
            case Key.D when ctrl:
                CommitFocusedEdit();
                _vm.ShowHosts();
                Execute(_vm.Hosts.DuplicateHostCommand);
                break;
            case Key.F when ctrl:
                _vm.ShowHosts();
                _vm.Hosts.RequestSearchFocus();
                break;
            case Key.F5:
                CommitFocusedEdit();
                Execute(_vm.Hosts.TestCommand);
                break;
            case Key.Enter when ctrl:
                CommitFocusedEdit();
                Execute(_vm.Hosts.ConnectCommand);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static void Execute(ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    private static bool IsTextInput(DependencyObject? element)
    {
        for (var d = element; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is System.Windows.Controls.TextBox || d is ICSharpCode.AvalonEdit.Editing.TextArea) return true;
        }
        return false;
    }

    /// <summary>Text boxes update on lost focus; push the pending value before a shortcut acts.</summary>
    public static void CommitFocusedEdit()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return;
        if (FindParent<ComboBox>(focused) is { } combo)
            combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
        else if (focused is System.Windows.Controls.TextBox tb)
            tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var d = child; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T match) return match;
        return null;
    }

    // ---------- palette ----------

    private void PaletteBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: _vm.MovePaletteSelection(1); e.Handled = true; break;
            case Key.Up: _vm.MovePaletteSelection(-1); e.Handled = true; break;
            case Key.Enter: _vm.PaletteConnect(); e.Handled = true; break;
            case Key.Escape: _vm.ClosePalette(); e.Handled = true; break;
        }
    }

    private void PaletteList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => _vm.PaletteConnect();

    private void PaletteBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => _vm.ClosePalette();

    // ---------- window placement & closing ----------

    private void RestorePlacement(WindowPlacement? p)
    {
        // Never open taller/wider than the screen's work area (small laptop screens, scaling).
        var work = SystemParameters.WorkArea;
        if (Height > work.Height) Height = work.Height;
        if (Width > work.Width) Width = work.Width;

        if (p is null) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var rect = new Rect(p.Left, p.Top, p.Width, p.Height);
        if (!screen.IntersectsWith(rect) || p.Width < MinWidth || p.Height < MinHeight) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = p.Left; Top = p.Top; Width = p.Width; Height = p.Height;
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        CommitFocusedEdit();
        if (_vm.Session.IsDirty)
        {
            var choice = _vm.Dialogs.Ask("Unsaved changes", "Save your changes to the ssh config before closing?",
                "Save", "Don't save");
            if (choice == Dialogs.DialogChoice.Close) { e.Cancel = true; return; }
            if (choice == Dialogs.DialogChoice.Primary)
            {
                e.Cancel = true;
                _ = SaveThenCloseAsync();
                return;
            }
        }

        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _vm.State.Window = new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
        _vm.SaveState();
        _vm.Dispose();
    }

    private async Task SaveThenCloseAsync()
    {
        await _vm.SaveCommand.ExecuteAsync(null);
        if (!_vm.Session.IsDirty) Close();
    }
}
