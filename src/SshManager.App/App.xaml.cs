using System.IO;
using System.Windows;
using SshManager.App.ViewModels;
using SshManager.Core.Config;
using SshManager.Core.Tools;

namespace SshManager.App;

public partial class App : Application
{
    // The installer (AppMutex) uses this name to ask the user to close the app before upgrading.
    private const string MutexName = "SshManager.SingleInstance";
    private const string ShowEventName = "SshManager.ShowWindow";
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ssh started us as its SSH_ASKPASS helper: answer one prompt on stdout and exit. No window, no mutex.
        if (Environment.GetEnvironmentVariable(AskPass.AliasVariable) is { Length: > 0 } askAlias)
        {
            Shutdown(AnswerAskPass(askAlias, string.Join(" ", e.Args)));
            return;
        }

        // One copy per user session: a second launch brings the first window forward and exits.
        // Test runs with --config are allowed side by side.
        if (!e.Args.Contains("--config"))
        {
            _instance = new Mutex(true, MutexName, out bool first);
            if (!first)
            {
                try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch (WaitHandleCannotBeOpenedException) { }
                Shutdown();
                return;
            }
            var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var listener = new Thread(() =>
            {
                while (show.WaitOne())
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (MainWindow is not { } w) return;
                        w.Show();
                        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                        w.Activate();
                    });
            }) { IsBackground = true, Name = "SingleInstance" };
            listener.Start();
        }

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

        var window = new MainWindow(new StartupOptions(configPath, Path.GetFullPath(sshDir),
            Arg(e.Args, "--state") is { } state ? Path.GetFullPath(state) : null, Arg(e.Args, "--ssh")));
        MainWindow = window;
        // "--tray" (used by Start with Windows) starts hidden in the notification area.
        if (!e.Args.Contains("--tray")) window.Show();
    }

    private static int AnswerAskPass(string alias, string prompt)
    {
        bool interactive = Environment.GetEnvironmentVariable(AskPass.ModeVariable) == "interactive";
        var answer = AskPass.Answer(prompt, alias, interactive, a => CredentialStore.Read(a),
            p => MessageBox.Show(
                p.Trim() + "\n\nOnly choose Yes if you expected to connect to a new server (or its fingerprint matches what the server owner gave you).",
                $"SSH Manager — new server: {alias}", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
        if (answer is null) return 1;
        Console.Out.Write(answer + "\n");
        Console.Out.Flush();
        return 0;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
