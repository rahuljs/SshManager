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

    private readonly TrayService _tray;
    private readonly IntPtr _hwnd;
    private bool _exiting;

    public MainWindow(StartupOptions options)
    {
        InitializeComponent();
        _vm = new ShellViewModel(options, theme => ThemeService.Apply(theme, this));
        DataContext = _vm;

        RestorePlacement(_vm.State.Window);
        Loaded += async (_, _) =>
        {
            ThemeService.Apply(_vm.State.Settings.Theme, this);
            try { await _vm.CheckForUpdatesAsync(manual: false); } catch { /* never block startup on the update check */ }
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsPaletteOpen) && _vm.IsPaletteOpen)
                Dispatcher.BeginInvoke(() => PaletteBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        };

        _tray = new TrayService(
            () => _vm.FavoriteAliases,
            () => _vm.RecentAliases,
            alias => _vm.ConnectAlias(alias),
            ShowFromTray,
            () => { ShowFromTray(); _vm.OpenPalette(); },
            ExitApp);

        // The handle exists before the window is shown, so the hotkey also works when starting in the tray.
        _hwnd = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        System.Windows.Interop.HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        _vm.Settings.ApplyHotkey = enable =>
        {
            WindowsIntegration.UnregisterQuickConnectHotkey(_hwnd);
            return !enable || WindowsIntegration.RegisterQuickConnectHotkey(_hwnd);
        };
        if (_vm.State.Settings.QuickConnectHotkey && !_vm.Settings.ApplyHotkey(true))
            _vm.Settings.HotkeyUnavailable = true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowsIntegration.WM_HOTKEY && wParam.ToInt32() == WindowsIntegration.HotkeyId)
        {
            ShowFromTray();
            _vm.OpenPalette();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Bring to the front even when another app has focus.
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApp()
    {
        _exiting = true;
        ShowFromTray();
        Close();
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
        {
            if (Services.UserEditCombo.GetEnabled(combo)) Services.UserEditCombo.Commit(combo);
            else combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
        }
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
        SavePlacement();

        // Close button with "keep running in tray": just hide. Exit from the tray really quits.
        if (!_exiting && _vm.State.Settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            _tray.NotifyStillRunning();
            return;
        }

        if (_vm.Session.IsDirty)
        {
            var choice = _vm.Dialogs.Ask("Unsaved changes", "Save your changes to the ssh config before closing?",
                "Save", "Don't save");
            if (choice == Dialogs.DialogChoice.Close) { e.Cancel = true; _exiting = false; return; }
            if (choice == Dialogs.DialogChoice.Primary)
            {
                e.Cancel = true;
                _ = SaveThenCloseAsync();
                return;
            }
        }

        int running = _vm.Tunnels.RunningCount;
        if (running > 0)
        {
            if (!_vm.Dialogs.Confirm("Tunnels are running", $"{running} tunnel(s) will be stopped when SSH Manager quits.", "Stop and quit"))
            {
                e.Cancel = true;
                _exiting = false;
                return;
            }
            _vm.Tunnels.StopAll();
        }

        if (_vm.Session.IsDirty)
        {
            _vm.Session.RevertUnsavedEffects();
            _vm.SaveState();
        }
        WindowsIntegration.UnregisterQuickConnectHotkey(_hwnd);
        _tray.Dispose();
        _vm.Dispose();
    }

    private void SavePlacement()
    {
        if (!IsVisible) return;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _vm.State.Window = new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
        _vm.SaveState();
    }

    private async Task SaveThenCloseAsync()
    {
        await _vm.SaveCommand.ExecuteAsync(null);
        if (!_vm.Session.IsDirty) { _exiting = true; Close(); }
    }
}
