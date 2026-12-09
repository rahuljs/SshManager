using System.ComponentModel;
using System.Diagnostics;

namespace SshManager.Core.Tools;

public sealed record CliResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Success => ExitCode == 0 && !TimedOut;

    public string Message
    {
        get
        {
            if (TimedOut) return "Timed out.";
            var text = string.IsNullOrWhiteSpace(StdErr) ? StdOut : StdErr;
            return text.Trim();
        }
    }
}

/// <summary>Thin wrapper over the Windows OpenSSH client (ssh.exe / ssh-keygen.exe).</summary>
public sealed class OpenSshCli
{
    public OpenSshCli(string? sshPath = null, string? sshKeygenPath = null)
    {
        SshPath = sshPath ?? Resolve("ssh.exe");
        SshKeygenPath = sshKeygenPath ?? Resolve("ssh-keygen.exe");
    }

    public string SshPath { get; }
    public string SshKeygenPath { get; }

    private static string Resolve(string exe)
    {
        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", exe);
        return File.Exists(system) ? system : exe; // fall back to PATH (e.g. Git for Windows)
    }

    /// <param name="input">Text written to the program's stdin (e.g. a script for <c>sh -s</c>); stdin is then closed.</param>
    public async Task<CliResult> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default, string? input = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}.");
        if (input is not null)
        {
            try { await process.StandardInput.WriteAsync(input); } catch (IOException) { /* process exited early */ }
        }
        process.StandardInput.Close(); // never wait for a password prompt

        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            return new CliResult(-1, await stdout, await stderr, TimedOut: true);
        }

        return new CliResult(process.ExitCode, await stdout, await stderr, TimedOut: false);
    }

    /// <summary>Asks ssh to parse a config file. Non-zero exit means the file has errors.</summary>
    public Task<CliResult> ValidateConfigAsync(string configPath, CancellationToken ct = default)
        => RunAsync(SshPath, ["-G", "-F", configPath, "sshmanager-validate"], TimeSpan.FromSeconds(10), ct);

    /// <summary>Settings ssh will actually use for <paramref name="alias"/> (<c>ssh -G</c>).</summary>
    public Task<CliResult> EffectiveConfigAsync(string alias, string configPath, CancellationToken ct = default)
        => RunAsync(SshPath, ["-G", "-F", configPath, alias], TimeSpan.FromSeconds(10), ct);

    /// <summary>Non-interactive login that runs <c>exit</c>: succeeds only if key/agent auth works.</summary>
    public Task<CliResult> TestConnectionAsync(string alias, string? configPath, CancellationToken ct = default)
    {
        var args = new List<string> { "-o", "BatchMode=yes", "-o", "ConnectTimeout=8" };
        if (configPath is not null) { args.Add("-F"); args.Add(configPath); }
        args.Add(alias);
        args.Add("exit");
        return RunAsync(SshPath, args, TimeSpan.FromSeconds(20), ct);
    }

    /// <summary>Opens an interactive session in Windows Terminal, or a console window if wt.exe is missing.</summary>
    public void OpenInTerminal(string alias, string? configPath)
    {
        var sshArgs = new List<string>();
        if (configPath is not null) { sshArgs.Add("-F"); sshArgs.Add(configPath); }
        sshArgs.Add(alias);
        RunInTerminal(alias, SshPath, sshArgs);
    }

    /// <summary>
    /// Runs any program in a visible terminal tab so the user can answer prompts (passwords,
    /// passphrases) themselves; nothing typed there passes through this app.
    /// </summary>
    public void RunInTerminal(string title, string exe, IEnumerable<string> args, bool keepOpen = false)
    {
        var argList = args.ToList();
        try
        {
            var wt = new ProcessStartInfo("wt.exe") { UseShellExecute = false };
            var command = keepOpen
                ? new[] { "cmd.exe", "/k", exe }.Concat(argList)
                : new[] { exe }.Concat(argList);
            foreach (var a in new[] { "new-tab", "--title", title }.Concat(command)) wt.ArgumentList.Add(a);
            Process.Start(wt);
        }
        catch (Win32Exception)
        {
            var quoted = string.Join(" ", argList.Select(Quote));
            Process.Start(new ProcessStartInfo("cmd.exe", $"/k \"{Quote(exe)} {quoted}\"") { UseShellExecute = true });
        }
    }

    /// <summary>
    /// Runs one command on a host in a visible terminal (<c>ssh -t</c>), so the user sees the output and types
    /// any sudo password or confirmation there. A temporary .cmd file avoids wt/cmd quoting problems.
    /// The remote command must not contain double quotes (use single quotes).
    /// </summary>
    public void RunRemoteInTerminal(string title, string alias, string? configPath, string remoteCommand, string? banner = null)
    {
        if (remoteCommand.Contains('"')) throw new ArgumentException("Remote command must not contain double quotes.", nameof(remoteCommand));
        static string Q(string s) => "\"" + s + "\"";
        static string Cmd(string s) => s.Replace("%", "%%"); // .cmd files expand %VAR%

        var flag = configPath is null ? "" : $"-F {Q(configPath)} ";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        if (banner is not null)
            foreach (var line in banner.Split('\n')) sb.AppendLine("echo " + Cmd(line.TrimEnd('\r')).Replace("&", "^&").Replace("<", "^<").Replace(">", "^>").Replace("|", "^|"));
        sb.AppendLine("echo.");
        sb.AppendLine($"{Q(SshPath)} -t {flag}{Q(alias)} {Q(Cmd(remoteCommand))}");
        sb.AppendLine("echo.");
        sb.AppendLine("echo Finished (exit code %ERRORLEVEL%). Go back to SSH Manager and press Refresh.");
        sb.AppendLine("pause");
        sb.AppendLine("del \"%~f0\" >nul 2>&1 & exit");

        var script = Path.Combine(Path.GetTempPath(), $"sshmanager-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, sb.ToString(), new System.Text.UTF8Encoding(false));
        RunInTerminal(title, "cmd.exe", ["/c", script]);
    }

    /// <summary>Starts a hidden, long-running ssh (used for tunnels). Caller owns the process.</summary>
    public Process StartHidden(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(SshPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ssh.");
        process.StandardInput.Close();
        return process;
    }

    public static string Quote(string s) => s.Contains(' ') || s.Length == 0 ? $"\"{s}\"" : s;
}
