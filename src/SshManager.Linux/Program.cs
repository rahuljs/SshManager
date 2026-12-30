using System.Net.Sockets;
using Avalonia;
using SshManager.Core.Tools;

namespace SshManager.App;

public static class Program
{
    /// <summary>Set when ssh asked about an unknown server while a person is watching: the app shows only that question.</summary>
    public static string? HostKeyPrompt { get; private set; }
    public static string HostKeyAlias { get; private set; } = "";
    public static bool HostKeyAccepted { get; set; }
    /// <summary>Brings the window forward; called when the app is started a second time.</summary>
    public static Action? ShowRequested { get; set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // ssh started us as its SSH_ASKPASS helper: answer one prompt on stdout and exit.
        if (Environment.GetEnvironmentVariable(AskPass.AliasVariable) is { Length: > 0 } alias) return AnswerAskPass(alias, string.Join(" ", args));

        // One copy per user session. Test runs with --config are allowed side by side.
        if (args.Contains("--config")) return Start(args);
        var path = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run && Directory.Exists(run) ? run : Path.GetTempPath(),
            $"sshmanager-{Environment.UserName}.sock");
        if (WakeOther(path)) return 0;
        using var listener = Listen(path);
        try { return Start(args); }
        finally { if (listener is not null) File.Delete(path); }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont(); // no LogToTrace: on Linux that writes to the system log

    private static int Start(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    private static bool WakeOther(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(path));
            return true;
        }
        catch (SocketException) { File.Delete(path); return false; } // left over from a crash
    }

    private static Socket? Listen(string path)
    {
        try
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Bind(new UnixDomainSocketEndPoint(path));
            socket.Listen(4);
            new Thread(() =>
            {
                try { while (true) { socket.Accept().Dispose(); ShowRequested?.Invoke(); } }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { /* the app is closing */ }
            }) { IsBackground = true, Name = "SingleInstance" }.Start();
            return socket;
        }
        catch (SocketException) { return null; }
    }

    private static int AnswerAskPass(string alias, string prompt)
    {
        bool interactive = Environment.GetEnvironmentVariable(AskPass.ModeVariable) == "interactive";
        string? answer;
        try
        {
            answer = AskPass.Answer(prompt, alias, interactive, a => CredentialStore.Read(a), p =>
            {
                (HostKeyPrompt, HostKeyAlias) = (p, alias);
                Start([]);
                return HostKeyAccepted;
            });
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine("SSH Manager: " + ex.Message);
            return 1;
        }
        if (answer is null) return 1;
        Console.Out.Write(answer + "\n");
        Console.Out.Flush();
        return 0;
    }
}
