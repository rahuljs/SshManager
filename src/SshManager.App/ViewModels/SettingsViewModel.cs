using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Services;
using SshManager.Core.State;

namespace SshManager.App.ViewModels;

public sealed partial class SettingsViewModel(
    AppState state, Action saveState, ConfigSession session, string statePath, Action<string> applyTheme) : ObservableObject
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
}
