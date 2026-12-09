using System.Windows;
using Wpf.Ui.Appearance;

namespace SshManager.App.Services;

public static class ThemeService
{
    private static bool _watching;

    /// <summary>"System" follows Windows light/dark live; "Light"/"Dark" pin the theme.</summary>
    public static void Apply(string theme, Window window)
    {
        switch (theme)
        {
            case "Light":
                ApplicationThemeManager.Apply(ApplicationTheme.Light);
                break;
            case "Dark":
                ApplicationThemeManager.Apply(ApplicationTheme.Dark);
                break;
            default:
                ApplicationThemeManager.ApplySystemTheme();
                if (!_watching)
                {
                    SystemThemeWatcher.Watch(window);
                    _watching = true;
                }
                break;
        }
    }
}
