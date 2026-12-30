using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SshManager.App.Dialogs;
using SshManager.App.Services;
using SshManager.App.ViewModels;
using SshManager.Core.Config;
using SshManager.Core.Tools;

namespace SshManager.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        ThemeService.Paint(this);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.HostKeyPrompt is { } prompt) desktop.Startup += (_, _) => AskHostKey(desktop, prompt);
            else StartMain(desktop);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static void StartMain(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var args = desktop.Args ?? [];
        // A bug in one action should show a message, never close the app with unsaved edits.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Console.Error.WriteLine(e.Exception);
            DialogWindow.Show(desktop.MainWindow, "Unexpected error", e.Exception.Message + "\n\nYour unsaved edits are still open; save or undo as needed.", "OK", close: "Close");
        };

        var configPath = Arg(args, "--config");
        var sshDir = Arg(args, "--ssh-dir")
                     ?? (configPath is null ? ConfigFileService.DefaultSshDirectory : Path.GetDirectoryName(Path.GetFullPath(configPath))!);
        var window = new MainWindow(new StartupOptions(configPath, Path.GetFullPath(sshDir),
            Arg(args, "--state") is { } state ? Path.GetFullPath(state) : null, Arg(args, "--ssh")));
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        Program.ShowRequested = () => Dispatcher.UIThread.Post(window.ShowFromTray);
        // "--tray" (used by start at login) begins hidden: a MainWindow that is not set yet is not shown.
        if (args.Contains("--tray")) Dispatcher.UIThread.Post(() => desktop.MainWindow = window);
        else desktop.MainWindow = window;
    }

    private static void AskHostKey(IClassicDesktopStyleApplicationLifetime desktop, string prompt)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(() =>
        {
            var choice = DialogWindow.Show(null, $"New server: {Program.HostKeyAlias}",
                prompt.Trim() + "\n\nOnly choose Yes if you expected to connect to a new server (or its fingerprint matches what the server owner gave you).",
                "Yes", close: "No", danger: true);
            Program.HostKeyAccepted = choice == DialogChoice.Primary;
            desktop.Shutdown();
        });
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
