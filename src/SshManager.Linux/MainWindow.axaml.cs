using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SshManager.App.Controls;
using SshManager.App.Dialogs;
using SshManager.App.Services;
using SshManager.App.ViewModels;
using SshManager.Core.State;

namespace SshManager.App;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _vm;
    private readonly TrayService _tray;
    private bool _exiting;

    /// <summary>For the designer and the XAML loader only.</summary>
    public MainWindow() : this(new StartupOptions(null, Core.Config.ConfigFileService.DefaultSshDirectory)) { }

    public MainWindow(StartupOptions options)
    {
        InitializeComponent();
        _vm = new ShellViewModel(options, theme => ThemeService.Apply(theme, this));
        DataContext = _vm;
        ThemeService.Apply(_vm.State.Settings.Theme, this);
        RestorePlacement(_vm.State.Window);

        Opened += OnFirstOpened;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsPaletteOpen) && _vm.IsPaletteOpen)
                Dispatcher.UIThread.Post(() => PaletteBox.Focus(), DispatcherPriority.Input);
        };
        _tray = new TrayService(() => _vm.FavoriteAliases, () => _vm.RecentAliases, _vm.ConnectAlias, ShowFromTray,
            () => { ShowFromTray(); _vm.OpenPalette(); }, ExitApp);
        _vm.Hosts.HostsView.Refresh();
        _vm.Hosts.RecentHosts.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(_tray.Update);
        ((System.Windows.Data.CollectionView)_vm.Hosts.HostsView).RowsChanged += (_, _) => _tray.Update();

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        PaletteBox.AddHandler(KeyDownEvent, OnPaletteKeyDown, RoutingStrategies.Tunnel);
        Closing += OnClosing;
    }

    private async void OnFirstOpened(object? sender, EventArgs e)
    {
        Opened -= OnFirstOpened;
        try { await _vm.CheckForUpdatesAsync(manual: false); } catch { /* never block startup on the update check */ }
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        _exiting = true;
        ShowFromTray();
        Close();
    }

    // ---------- keyboard ----------

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers == KeyModifiers.Control;
        if (_vm.IsPaletteOpen)
        {
            if (e.Key == Key.Escape) { _vm.ClosePalette(); e.Handled = true; }
            return;
        }
        bool typing = FocusManager?.GetFocusedElement() is Visual v &&
                      (v is Avalonia.Controls.TextBox || v.FindAncestorOfType<Avalonia.Controls.TextBox>() is not null || v is AvaloniaEdit.Editing.TextArea);
        switch (e.Key)
        {
            case Key.S when ctrl: CommitFocusedEdit(this); Execute(_vm.SaveCommand); break;
            case Key.Z when ctrl && !typing: Execute(_vm.UndoCommand); break;
            case Key.Y when ctrl && !typing: Execute(_vm.RedoCommand); break;
            case Key.K when ctrl: CommitFocusedEdit(this); _vm.OpenPalette(); break;
            case Key.N when ctrl: CommitFocusedEdit(this); _vm.ShowHosts(); Execute(_vm.Hosts.NewHostCommand); break;
            case Key.D when ctrl: CommitFocusedEdit(this); _vm.ShowHosts(); Execute(_vm.Hosts.DuplicateHostCommand); break;
            case Key.F when ctrl: _vm.ShowHosts(); Dispatcher.UIThread.Post(_vm.Hosts.RequestSearchFocus, DispatcherPriority.Loaded); break;
            case Key.F5: CommitFocusedEdit(this); Execute(_vm.Hosts.TestCommand); break;
            // The command box uses Ctrl+Enter itself (runs the command).
            case Key.Enter when ctrl && FocusManager?.GetFocusedElement() is not Control { Name: "CommandBox" }:
                CommitFocusedEdit(this); Execute(_vm.Hosts.ConnectCommand); break;
            default: return;
        }
        e.Handled = true;
    }

    private static void Execute(ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    /// <summary>Text boxes update when they lose focus; push the pending value before a shortcut or dialog button acts.</summary>
    public static void CommitFocusedEdit(TopLevel top)
    {
        if (top.FocusManager?.GetFocusedElement() is not Visual focused) return;
        if ((focused as EditCombo ?? focused.FindAncestorOfType<EditCombo>()) is { } combo) combo.Commit();
        else if (focused is Avalonia.Controls.TextBox box) BindingOperations.GetBindingExpressionBase(box, Avalonia.Controls.TextBox.TextProperty)?.UpdateSource();
    }

    // ---------- palette ----------

    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: _vm.MovePaletteSelection(1); break;
            case Key.Up: _vm.MovePaletteSelection(-1); break;
            case Key.Enter: _vm.PaletteConnect(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void PaletteList_DoubleTapped(object? sender, TappedEventArgs e) => _vm.PaletteConnect();
    private void PaletteBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e) => _vm.ClosePalette();

    // ---------- window placement & closing ----------

    private void RestorePlacement(WindowPlacement? p)
    {
        if (p is null || p.Width < MinWidth || p.Height < MinHeight) return;
        (Width, Height) = (p.Width, p.Height);
        var spot = new PixelPoint((int)p.Left, (int)p.Top);
        if (Screens.All.Any(s => s.WorkingArea.Contains(spot + new PixelVector(60, 20))))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = spot;
        }
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        if (!IsVisible) return;
        var max = WindowState == WindowState.Maximized;
        var old = _vm.State.Window;
        _vm.State.Window = max && old is not null ? old with { Maximized = true } : new WindowPlacement(Position.X, Position.Y, Width, Height, max);
        _vm.SaveState();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        CommitFocusedEdit(this);
        SavePlacement();

        if (!_exiting && _vm.State.Settings.CloseToTray && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (_vm.Session.IsDirty)
        {
            var choice = _vm.Dialogs.Ask("Unsaved changes", "Save your changes to the ssh config before closing?", "Save", "Don't save");
            if (choice == DialogChoice.Close) { e.Cancel = true; _exiting = false; return; }
            if (choice == DialogChoice.Primary) { e.Cancel = true; _ = SaveThenCloseAsync(); return; }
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
        _tray.Dispose();
        _vm.Dispose();
    }

    private async Task SaveThenCloseAsync()
    {
        await _vm.SaveCommand.ExecuteAsync(null);
        if (!_vm.Session.IsDirty) { _exiting = true; Close(); }
    }
}
