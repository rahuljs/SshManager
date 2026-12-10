using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Services;
using SshManager.Core.State;
using SshManager.Core.Tools;

namespace SshManager.App.ViewModels;

public sealed partial class SettingsViewModel(
    AppState state, Action saveState, ConfigSession session, string statePath, Action<string> applyTheme,
    Func<Task<string>> checkForUpdates) : ObservableObject
{
    public IReadOnlyList<string> Themes { get; } = ["System", "Light", "Dark"];

    public string Theme
    {
        get => state.Settings.Theme;
        set
        {
            if (value == state.Settings.Theme) return;
            state.Settings.Theme = value;
            applyTheme(value);
            saveState();
            OnPropertyChanged();
        }
    }

    public bool ReviewBeforeSave
    {
        get => state.Settings.ReviewBeforeSave;
        set { state.Settings.ReviewBeforeSave = value; saveState(); OnPropertyChanged(); }
    }

    public bool CloseToTray
    {
        get => state.Settings.CloseToTray;
        set { state.Settings.CloseToTray = value; saveState(); OnPropertyChanged(); }
    }

    /// <summary>Set by the window: (enable) → whether the hotkey could be registered.</summary>
    public Func<bool, bool>? ApplyHotkey { get; set; }

    public bool QuickConnectHotkey
    {
        get => state.Settings.QuickConnectHotkey;
        set
        {
            state.Settings.QuickConnectHotkey = value;
            saveState();
            OnPropertyChanged();
            HotkeyUnavailable = value && ApplyHotkey?.Invoke(value) == false;
            if (!value) ApplyHotkey?.Invoke(false);
        }
    }

    [ObservableProperty] private bool _hotkeyUnavailable;

    /// <summary>Opt-in: writes/removes an HKCU Run entry that starts the app in the tray.</summary>
    public bool StartWithWindows
    {
        get => WindowsIntegration.IsStartWithWindowsEnabled();
        set
        {
            WindowsIntegration.SetStartWithWindows(value);
            state.Settings.StartWithWindows = value;
            saveState();
            OnPropertyChanged();
        }
    }

    public string ConfigPath => session.Main.File.ConfigPath;
    public string SshDirectory => session.SshDirectory;
    public string StatePath => statePath;
    public IEnumerable<string> IncludedFiles => session.Sources.Where(s => !s.IsMain).Select(s => s.File.ConfigPath);

    [RelayCommand]
    private void OpenSshFolder() => OpenFolder(SshDirectory);

    [RelayCommand]
    private void OpenStateFolder() => OpenFolder(Path.GetDirectoryName(statePath)!);

    private static void OpenFolder(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    public void RefreshPaths() => OnPropertyChanged(nameof(IncludedFiles));

    // ---------- About & updates ----------

    public string VersionText => "Version " + AppInfo.VersionText;

    public bool CheckForUpdates
    {
        get => state.Settings.CheckForUpdates;
        set { state.Settings.CheckForUpdates = value; saveState(); OnPropertyChanged(); }
    }

    [ObservableProperty] private string? _updateStatus;
    [ObservableProperty] private bool _isCheckingUpdates;

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        if (IsCheckingUpdates) return;
        IsCheckingUpdates = true;
        UpdateStatus = "Checking…";
        try { UpdateStatus = await checkForUpdates(); }
        finally { IsCheckingUpdates = false; }
    }

    [RelayCommand] private void OpenGitHub() => ShellViewModel.OpenUrl(ReleaseCheck.RepoUrl);
    [RelayCommand] private void OpenReleases() => ShellViewModel.OpenUrl(ReleaseCheck.ReleasesUrl);
}
