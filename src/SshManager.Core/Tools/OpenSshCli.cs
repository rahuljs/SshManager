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

    public async Task<CliResult> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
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

        try
        {
            var wt = new ProcessStartInfo("wt.exe") { UseShellExecute = false };
            foreach (var a in new[] { "new-tab", "--title", alias, SshPath }.Concat(sshArgs)) wt.ArgumentList.Add(a);
            Process.Start(wt);
        }
        catch (Win32Exception)
        {
            var quoted = string.Join(" ", sshArgs.Select(Quote));
            Process.Start(new ProcessStartInfo("cmd.exe", $"/k \"{Quote(SshPath)} {quoted}\"") { UseShellExecute = true });
        }
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}
