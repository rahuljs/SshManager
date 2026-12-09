using System.IO;
using System.Windows;
using SshManager.App.ViewModels;
using SshManager.Core.Config;

namespace SshManager.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A bug in one action should show a message, never close the app with unsaved edits.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            MessageBox.Show(args.Exception.Message + "\n\nYour unsaved edits are still open; save or undo as needed.",
                "SSH Manager — unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        var configPath = Arg(e.Args, "--config");
        var sshDir = Arg(e.Args, "--ssh-dir")
                     ?? (configPath is null ? ConfigFileService.DefaultSshDirectory : Path.GetDirectoryName(Path.GetFullPath(configPath))!);

        var window = new MainWindow(new StartupOptions(configPath, Path.GetFullPath(sshDir)));
        MainWindow = window;
        // "--tray" (used by Start with Windows) starts hidden in the notification area.
        if (!e.Args.Contains("--tray")) window.Show();
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
