using System.Text;
using SshManager.Core.Tools;

namespace SshManager.Core.Remote;

/// <summary>Output of a probe script (text after the OS marker line), the detected OS, or an error.</summary>
public sealed record RemoteRun(string Output, DeviceType Detected, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Runs read-only probe scripts over a non-interactive ssh login (BatchMode, key/agent only).
/// Linux: the script is sent on stdin to <c>sh -s</c>, wrapped in a function whose stdin is
/// /dev/null so no command inside can swallow the rest of the script or wait for input.
/// Windows: a tiny encoded PowerShell bootstrap reads the script from stdin and runs it.
/// Every script first prints <c>OS_FAMILY=...</c>, which is how success and the OS are detected.
/// </summary>
public static class RemoteShell
{
    public const string Marker = "OS_FAMILY=";

    private const string WindowsBootstrap = "$s = [Console]::In.ReadToEnd(); Invoke-Expression $s";

    public static string WrapLinux(string script)
        => "probe_main() {\necho \"OS_FAMILY=$(uname -s)\"\n" + script.Replace("\r\n", "\n").TrimEnd() + "\n}\nprobe_main </dev/null 2>/dev/null\n";

    public static string WrapWindows(string script)
        => "$ProgressPreference = 'SilentlyContinue'\r\n$ErrorActionPreference = 'SilentlyContinue'\r\n'OS_FAMILY=Windows'\r\n" + script;

    public static IReadOnlyList<string> WindowsCommand()
        => ["powershell", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsBootstrap))];

    public static async Task<RemoteRun> RunAsync(OpenSshCli cli, string alias, string? configPath, DeviceType type,
        string linuxScript, string windowsScript, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(60);

        if (type != DeviceType.Windows)
        {
            var result = await Ssh(cli, alias, configPath, ["sh", "-s"], WrapLinux(linuxScript), limit, ct);
            var family = FamilyOf(result.StdOut);
            bool unixLike = family is not null && !family.Contains("MINGW", StringComparison.OrdinalIgnoreCase)
                                               && !family.Contains("MSYS", StringComparison.OrdinalIgnoreCase)
                                               && !family.Contains("CYGWIN", StringComparison.OrdinalIgnoreCase);
            if (unixLike)
                return new RemoteRun(AfterMarker(result.StdOut), family!.Equals("Linux", StringComparison.OrdinalIgnoreCase) ? DeviceType.Linux : DeviceType.Any, null);
            // 255 = ssh itself failed (auth, network): trying the Windows command won't help.
            if (type == DeviceType.Linux || result.ExitCode == 255 || result.TimedOut)
                return new RemoteRun("", DeviceType.Any, Explain(result, "Linux", cli.UsesSavedPassword(alias)));
        }

        var win = await Ssh(cli, alias, configPath, WindowsCommand(), WrapWindows(windowsScript), limit, ct);
        return FamilyOf(win.StdOut) is not null
            ? new RemoteRun(AfterMarker(win.StdOut), DeviceType.Windows, null)
            : new RemoteRun("", DeviceType.Any, Explain(win, "Windows", cli.UsesSavedPassword(alias)));
    }

    private static Task<CliResult> Ssh(OpenSshCli cli, string alias, string? configPath, IEnumerable<string> command, string input, TimeSpan timeout, CancellationToken ct)
    {
        var (args, env) = cli.LoginFor(alias);
        args.Add("-T");
        if (configPath is not null) { args.Add("-F"); args.Add(configPath); }
        args.Add(alias);
        args.AddRange(command);
        return cli.RunAsync(cli.SshPath, args, timeout, ct, input, env);
    }

    private static string? FamilyOf(string output)
    {
        foreach (var line in output.Split('\n'))
            if (line.StartsWith(Marker, StringComparison.Ordinal)) return line[Marker.Length..].Trim();
        return null;
    }

    /// <summary>Everything after the marker line (drops MOTD/banner noise printed before it).</summary>
    public static string AfterMarker(string output)
    {
        int i = output.IndexOf(Marker, StringComparison.Ordinal);
        if (i < 0) return output;
        int nl = output.IndexOf('\n', i);
        return nl < 0 ? "" : output[(nl + 1)..];
    }

    /// <summary>POSIX single-quote escaping.</summary>
    public static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>PowerShell single-quoted string literal.</summary>
    public static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";

    public static string Explain(CliResult result, string tried, bool savedPassword = false)
    {
        if (result.TimedOut) return "Timed out waiting for the server.";
        var message = result.StdErr.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#<") && !l.StartsWith("Warning: Permanently added"))
                      ?? result.StdOut.Trim();
        return LoginProblem(result.StdErr, savedPassword) ?? (string.IsNullOrEmpty(message)
            ? $"The server didn't answer the {tried} commands. Check the device type on the Settings tab."
            : message);
    }

    /// <summary>Plain-language explanation for ssh login failures, or null if the message is something else.</summary>
    public static string? LoginProblem(string message, bool savedPassword)
    {
        if (message.Contains("Host key verification failed", StringComparison.OrdinalIgnoreCase))
            return "This PC doesn't know the server's identity yet. Press Connect once and confirm its fingerprint, then try again.";
        if (message.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED", StringComparison.OrdinalIgnoreCase))
            return "The server's identity (host key) has changed since you last connected. This can mean the server was reinstalled — or that someone is intercepting the connection. Check with the server's owner before connecting.";
        if (message.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
            return savedPassword
                ? "The server rejected the saved password. Update it on the host's Settings tab (Password ▸ Change)."
                : "This server wants a password. On the host's Settings tab choose Set up key login (one password, then no more), or Save password.";
        return null;
    }
}
