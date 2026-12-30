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

/// <summary>Thin wrapper over the system's OpenSSH client (ssh / ssh-keygen).</summary>
public sealed class OpenSshCli
{
    public OpenSshCli(string? sshPath = null, string? sshKeygenPath = null)
    {
        SshPath = sshPath ?? Resolve("ssh");
        SshKeygenPath = sshKeygenPath ?? Resolve("ssh-keygen");
    }

    public string SshPath { get; }
    public string SshKeygenPath { get; }

    // ---------- saved-password logins (opt-in, see CredentialStore / AskPass) ----------

    /// <summary>The program ssh runs to ask for a password (SshManager.exe). Null = key/agent login only.</summary>
    public string? AskPassProgram { get; set; }

    /// <summary>Whether a host alias has a saved password. Set by the app (Credential Manager lookup).</summary>
    public Func<string, bool>? HasSavedPassword { get; set; }

    public bool UsesSavedPassword(string alias) => AskPassProgram is not null && HasSavedPassword?.Invoke(alias) == true;

    /// <summary>
    /// Login options for a non-interactive ssh: key/agent only (BatchMode, fails instead of prompting), or,
    /// for a host with a saved password, prompts answered by the helper with a single attempt.
    /// </summary>
    public (List<string> Options, IReadOnlyDictionary<string, string>? Environment) LoginFor(string alias)
        => UsesSavedPassword(alias)
            ? ([.. AskPass.PasswordOptions, .. NoRemoteCommand, "-o", "RequestTTY=no", "-o", "ConnectTimeout=8"], AskPass.Environment(AskPassProgram!, alias, interactive: false))
            : (["-o", "BatchMode=yes", .. NoRemoteCommand, "-o", "RequestTTY=no", "-o", "ConnectTimeout=8"], null);

    /// <summary>
    /// Whenever SSH Manager sends its own command, a RemoteCommand in the host's config would make ssh refuse
    /// ("Cannot execute command-line and remote command"); "none" switches it off for that call only.
    /// </summary>
    public static readonly IReadOnlyList<string> NoRemoteCommand = ["-o", "RemoteCommand=none"];

    /// <summary>"set" lines for a .cmd file ("export" lines for a Linux script) so ssh in a visible terminal uses the saved password (empty if none).</summary>
    public string TerminalEnvironmentLines(string alias)
    {
        if (!UsesSavedPassword(alias)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var (name, value) in AskPass.Environment(AskPassProgram!, alias, interactive: true))
            if (OperatingSystem.IsWindows()) sb.AppendLine($"set \"{name}={value.Replace("%", "%%").Replace("\"", "")}\"");
            else sb.Append($"export {name}={LinuxTerminal.Quote(value)}\n");
        return sb.ToString();
    }

    /// <summary>Extra ssh options for a terminal session with a saved password ("" if none).</summary>
    public string TerminalOptions(string alias) => UsesSavedPassword(alias) ? "-o NumberOfPasswordPrompts=1 " : "";

    /// <summary>Terminal options for a call that sends its own command (also overrides a host's RemoteCommand).</summary>
    public string CommandOptions(string alias) => TerminalOptions(alias) + "-o RemoteCommand=none ";

    private static string Resolve(string program)
    {
        if (!OperatingSystem.IsWindows()) return File.Exists("/usr/bin/" + program) ? "/usr/bin/" + program : program;
        var exe = program + ".exe";
        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", exe);
        return File.Exists(system) ? system : exe; // fall back to PATH (e.g. Git for Windows)
    }

    /// <param name="input">Text written to the program's stdin (e.g. a script for <c>sh -s</c>); stdin is then closed.</param>
    public async Task<CliResult> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default, string? input = null,
        IReadOnlyDictionary<string, string>? environment = null)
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
        if (environment is not null) foreach (var (k, v) in environment) psi.Environment[k] = v;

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

    /// <summary>
    /// Runs one command on a host and streams its output line by line (stdout and stderr together).
    /// Non-interactive: key/agent login or the saved password, stdin closed. Cancel = kill ssh.
    /// Returns ssh's exit code (the remote command's, or 255 when ssh itself failed), or -1 when stopped / timed out.
    /// </summary>
    public async Task<int> StreamRemoteAsync(string alias, string? configPath, string remoteCommand, Action<string> onLine,
        TimeSpan timeout, CancellationToken ct = default)
    {
        var (args, env) = LoginFor(alias);
        args.Add("-T");
        if (configPath is not null) { args.Add("-F"); args.Add(configPath); }
        args.Add(alias);
        args.Add(remoteCommand);

        var psi = new ProcessStartInfo(SshPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;

        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        if (!process.Start()) throw new InvalidOperationException("Could not start ssh.");
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
            process.WaitForExit(); // flush the async readers
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            return -1;
        }
    }

    /// <summary>Opens a terminal that runs a command in a folder (interactive: sudo passwords, prompts, editors).</summary>
    public void RunCommandInTerminal(string title, string alias, string? configPath, string folder, string command, bool windows)
        => RunRemoteInTerminal(title, alias, configPath, Remote.CommandScript.RemoteCommand(folder, command, windows, inApp: false),
            $"SSH Manager: {alias}" + (folder.Length > 0 ? $" in {folder}" : "") + "\n> " + command.Replace("\r\n", "\n").Split('\n')[0] + (command.Contains('\n') ? " ..." : ""));
    /// <summary>Asks ssh to parse a config file. Non-zero exit means the file has errors.</summary>
    public Task<CliResult> ValidateConfigAsync(string configPath, CancellationToken ct = default)
        => RunAsync(SshPath, ["-G", "-F", configPath, "sshmanager-validate"], TimeSpan.FromSeconds(10), ct);

    /// <summary>Settings ssh will actually use for <paramref name="alias"/> (<c>ssh -G</c>).</summary>
    public Task<CliResult> EffectiveConfigAsync(string alias, string configPath, CancellationToken ct = default)
        => RunAsync(SshPath, ["-G", "-F", configPath, alias], TimeSpan.FromSeconds(10), ct);

    /// <summary>Non-interactive login that runs <c>exit</c>: key/agent auth, or the saved password if the host has one.</summary>
    public Task<CliResult> TestConnectionAsync(string alias, string? configPath, CancellationToken ct = default)
    {
        var (args, env) = LoginFor(alias);
        if (configPath is not null) { args.Add("-F"); args.Add(configPath); }
        args.Add(alias);
        args.Add("exit");
        return RunAsync(SshPath, args, TimeSpan.FromSeconds(20), ct, environment: env);
    }

    /// <summary>Opens an interactive session in Windows Terminal, or a console window if wt.exe is missing.</summary>
    /// <param name="remoteCommand">Optional command run with a terminal (<c>ssh -t</c>), e.g. the start-folder script. Must not contain double quotes.</param>
    public void OpenInTerminal(string alias, string? configPath, string? remoteCommand = null)
    {
        if (remoteCommand is not null && remoteCommand.Contains('"')) throw new ArgumentException("Remote command must not contain double quotes.", nameof(remoteCommand));
        if (!OperatingSystem.IsWindows())
        {
            var line = TerminalEnvironmentLines(alias) + LinuxTerminal.Quote(SshPath) + " " +
                       (remoteCommand is null ? TerminalOptions(alias) : "-t " + CommandOptions(alias)) +
                       (configPath is null ? "" : $"-F {LinuxTerminal.Quote(configPath)} ") + LinuxTerminal.Quote(alias) +
                       (remoteCommand is null ? "" : " " + LinuxTerminal.Quote(remoteCommand));
            var hint = UsesSavedPassword(alias)
                ? "echo 'If it says Permission denied, the saved password is wrong or changed: update it on the host'\\''s Settings tab.'\n" : "";
            // 255 = ssh itself failed: keep the window open so the message can be read.
            LinuxTerminal.Run(alias, line + "\nif [ $? -eq 255 ]; then\necho\n" + hint + "read -rp 'Press Enter to close.'\nfi");
            return;
        }
        var tail = remoteCommand is null ? "" : $" \"{remoteCommand.Replace("%", "%%")}\"";
        if (UsesSavedPassword(alias))
        {
            // Via a .cmd so ssh gets the helper variables (the password itself never leaves Credential Manager).
            var flag = configPath is null ? "" : $"-F \"{configPath}\" ";
            var cmd = new System.Text.StringBuilder();
            cmd.AppendLine("@echo off");
            cmd.Append(TerminalEnvironmentLines(alias));
            cmd.AppendLine($"\"{SshPath}\" {(remoteCommand is null ? TerminalOptions(alias) : "-t " + CommandOptions(alias))}{flag}\"{alias.Replace("%", "%%")}\"{tail}");
            cmd.AppendLine("if errorlevel 255 (echo. & echo If it says Permission denied, the saved password is wrong or changed: update it on the host's Settings tab. & pause)");
            cmd.AppendLine("(goto) 2>nul & del \"%~f0\"");
            var path = Path.Combine(Path.GetTempPath(), $"sshmanager-{Guid.NewGuid():N}.cmd");
            File.WriteAllText(path, cmd.ToString(), new System.Text.UTF8Encoding(false));
            RunInTerminal(alias, "cmd.exe", ["/c", path]);
            return;
        }
        var sshArgs = new List<string>();
        if (remoteCommand is not null) { sshArgs.Add("-t"); sshArgs.AddRange(NoRemoteCommand); }
        if (configPath is not null) { sshArgs.Add("-F"); sshArgs.Add(configPath); }
        sshArgs.Add(alias);
        if (remoteCommand is not null) sshArgs.Add(remoteCommand);
        RunInTerminal(alias, SshPath, sshArgs);
    }

    /// <summary>
    /// Runs any program in a visible terminal tab so the user can answer prompts (passwords,
    /// passphrases) themselves; nothing typed there passes through this app.
    /// </summary>
    public void RunInTerminal(string title, string exe, IEnumerable<string> args, bool keepOpen = false)
    {
        var argList = args.ToList();
        if (!OperatingSystem.IsWindows())
        {
            LinuxTerminal.Run(title, string.Join(" ", argList.Prepend(exe).Select(LinuxTerminal.Quote)) +
                                     (keepOpen ? "\necho\nread -rp 'Press Enter to close.'" : "\n[ $? -eq 0 ] || read -rp 'Press Enter to close.'"));
            return;
        }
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
        if (!OperatingSystem.IsWindows())
        {
            var q = LinuxTerminal.Quote;
            LinuxTerminal.Run(title,
                (banner is null ? "" : string.Concat(banner.Split('\n').Select(l => $"printf '%s\\n' {q(l.TrimEnd('\r'))}\n"))) + "echo\n" +
                TerminalEnvironmentLines(alias) +
                $"{q(SshPath)} -t {CommandOptions(alias)}{(configPath is null ? "" : $"-F {q(configPath)} ")}{q(alias)} {q(remoteCommand)}\n" +
                "code=$?\necho\necho \"Finished (exit code $code).\"\nread -rp 'Press Enter to close.'");
            return;
        }
        static string Q(string s) => "\"" + s + "\"";
        static string Cmd(string s) => s.Replace("%", "%%"); // .cmd files expand %VAR%

        var flag = configPath is null ? "" : $"-F {Q(configPath)} ";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        if (banner is not null)
            foreach (var line in banner.Split('\n')) sb.AppendLine("echo " + Cmd(line.TrimEnd('\r')).Replace("&", "^&").Replace("<", "^<").Replace(">", "^>").Replace("|", "^|"));
        sb.AppendLine("echo.");
        sb.Append(TerminalEnvironmentLines(alias));
        sb.AppendLine($"{Q(SshPath)} -t {CommandOptions(alias)}{flag}{Q(alias)} {Q(Cmd(remoteCommand))}");
        sb.AppendLine("echo.");
        sb.AppendLine("echo Finished (exit code %ERRORLEVEL%).");
        sb.AppendLine("pause");
        sb.AppendLine("del \"%~f0\" >nul 2>&1 & exit");

        var script = Path.Combine(Path.GetTempPath(), $"sshmanager-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, sb.ToString(), new System.Text.UTF8Encoding(false));
        RunInTerminal(title, "cmd.exe", ["/c", script]);
    }

    /// <summary>
    /// Starts a hidden, long-running ssh (used for tunnels). Caller owns the process. With <paramref name="alias"/>
    /// and a saved password, BatchMode is relaxed so the helper can answer the password prompt.
    /// </summary>
    public Process StartHidden(IEnumerable<string> args, string? alias = null)
    {
        if (alias is not null && UsesSavedPassword(alias))
            args = AskPass.PasswordOptions.Concat(args.Select(a => a.Equals("BatchMode=yes", StringComparison.OrdinalIgnoreCase) ? "BatchMode=no" : a));
        var psi = new ProcessStartInfo(SshPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (alias is not null && UsesSavedPassword(alias))
            foreach (var (k, v) in AskPass.Environment(AskPassProgram!, alias, interactive: false)) psi.Environment[k] = v;
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ssh.");
        process.StandardInput.Close();
        return process;
    }

    public static string Quote(string s) => s.Contains(' ') || s.Length == 0 ? $"\"{s}\"" : s;
}
