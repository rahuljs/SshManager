using System.Text;
using SshManager.Core.Tools;

namespace SshManager.Core.Keys;

/// <summary>
/// Key operations through ssh-keygen. Anything that needs a passphrase or password runs in a
/// visible terminal so the user types it there; this class never sees secrets.
/// </summary>
public sealed class KeyService(OpenSshCli cli, string sshDirectory)
{
    public string SshDirectory { get; } = sshDirectory;

    public async Task<IReadOnlyList<KeyInfo>> ListAsync(CancellationToken ct = default)
    {
        var tasks = KeyLocator.ListPrivateKeyPaths(SshDirectory).Select(p => InspectAsync(p, ct)).ToList();
        var keys = (await Task.WhenAll(tasks)).ToList();

        foreach (var ppk in KeyLocator.ListPuttyKeys(SshDirectory))
            keys.Add(new KeyInfo { PrivatePath = ppk, Format = KeyFormat.Putty, HasPublic = false, PermissionProblems = Problems(ppk) });

        return keys.OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<KeyInfo> InspectAsync(string privatePath, CancellationToken ct = default)
    {
        var pub = privatePath + ".pub";
        bool hasPub = File.Exists(pub);
        var header = KeyLocator.ReadHeader(privatePath) ?? "";

        var fp = await cli.RunAsync(cli.SshKeygenPath, ["-l", "-f", hasPub ? pub : privatePath], TimeSpan.FromSeconds(10), ct);
        // -P "" is an empty passphrase, not a secret: it only succeeds if the key has none.
        var noPass = await cli.RunAsync(cli.SshKeygenPath, ["-y", "-P", "", "-f", privatePath], TimeSpan.FromSeconds(10), ct);
        var parsed = fp.Success ? Fingerprint.Parse(fp.StdOut) : null;

        return new KeyInfo
        {
            PrivatePath = privatePath,
            HasPublic = hasPub,
            Format = header.Contains("OPENSSH") ? KeyFormat.OpenSsh : KeyFormat.Pem,
            Type = parsed?.Type,
            Bits = parsed?.Bits,
            Fingerprint = parsed?.Hash,
            Comment = parsed?.Comment,
            HasPassphrase = noPass.Success ? false : noPass.Message.Contains("passphrase", StringComparison.OrdinalIgnoreCase) ? true : null,
            PermissionProblems = Problems(privatePath),
        };
    }

    private static IReadOnlyList<string> Problems(string path)
        => KeyPermissions.FindProblems(path);

    public string PathFor(string name) => Path.Combine(SshDirectory, name);

    public static string? ValidateName(string name, string sshDirectory)
    {
        if (string.IsNullOrWhiteSpace(name)) return "File name is required.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(' ')) return "Use a simple file name without spaces.";
        if (File.Exists(Path.Combine(sshDirectory, name)) || File.Exists(Path.Combine(sshDirectory, name + ".pub")))
            return "A key with that name already exists.";
        return null;
    }

    public static IReadOnlyList<string> GenerateArgs(string path, string type, string comment, bool emptyPassphrase)
    {
        var args = new List<string> { "-t", type == "rsa" ? "rsa" : "ed25519" };
        if (type == "rsa") { args.Add("-b"); args.Add("4096"); }
        args.AddRange(["-f", path, "-C", comment]);
        if (emptyPassphrase) { args.Add("-N"); args.Add(""); }
        return args;
    }

    /// <summary>Creates a key with no passphrase, without showing a window.</summary>
    public Task<CliResult> GenerateAsync(string name, string type, string comment)
        => cli.RunAsync(cli.SshKeygenPath, GenerateArgs(PathFor(name), type, SafeComment(comment), emptyPassphrase: true), TimeSpan.FromSeconds(60));

    /// <summary>Opens a terminal where ssh-keygen asks for the passphrase itself.</summary>
    public void GenerateInTerminal(string name, string type, string comment)
    {
        var args = GenerateArgs(PathFor(name), type, SafeComment(comment), emptyPassphrase: false);
        RunScript("Generate key", $"{Q(cli.SshKeygenPath)} {string.Join(" ", args.Select(Q))}");
    }

    /// <summary>Recreates key.pub. Keys without a passphrase are done silently; others in a terminal.</summary>
    public async Task<bool> RebuildPublicAsync(KeyInfo key)
    {
        var result = await cli.RunAsync(cli.SshKeygenPath, ["-y", "-P", "", "-f", key.PrivatePath], TimeSpan.FromSeconds(10));
        if (result.Success)
        {
            await File.WriteAllTextAsync(key.PublicPath, result.StdOut.TrimEnd() + "\n", new UTF8Encoding(false));
            return true;
        }
        RunScript("Rebuild public key", $"{Q(cli.SshKeygenPath)} -y -f {Q(key.PrivatePath)} > {Q(key.PublicPath)}");
        return false;
    }

    /// <summary>
    /// ssh-copy-id equivalent: a small shell script (with the public key inside) is piped to
    /// <c>ssh alias sh -s</c> in a terminal, so the user can answer the password prompt.
    /// The key is appended only if it is not already in authorized_keys.
    /// </summary>
    public void InstallOnServer(KeyInfo key, string alias, string? configPath)
    {
        var publicKey = File.ReadAllText(key.PublicPath).Trim().Split('\n')[0].Trim();
        var remote = BuildInstallScript(publicKey);

        var scriptPath = Path.Combine(Path.GetTempPath(), $"sshmanager-install-{Guid.NewGuid():N}.sh");
        File.WriteAllText(scriptPath, remote, new UTF8Encoding(false));

        var flag = configPath is null ? "" : $"-F {Q(configPath)} ";
        RunScript("Install key on " + alias,
            cli.TerminalEnvironmentLines(alias) + $"{Q(cli.SshPath)} {cli.CommandOptions(alias)}{flag}{Q(alias)} sh -s < {Q(scriptPath)}",
            cleanup: scriptPath);
    }

    public static string BuildInstallScript(string publicKey)
    {
        var quoted = "'" + publicKey.Replace("'", "'\\''") + "'";
        return string.Join("\n",
            "umask 077",
            "mkdir -p ~/.ssh",
            "touch ~/.ssh/authorized_keys",
            $"KEY={quoted}",
            "if grep -qxF \"$KEY\" ~/.ssh/authorized_keys; then echo 'Key was already installed.';",
            "else printf '%s\\n' \"$KEY\" >> ~/.ssh/authorized_keys && echo 'Key installed.'; fi",
            "chmod 700 ~/.ssh; chmod 600 ~/.ssh/authorized_keys",
            "") ;
    }

    public static string? FindPuttygen()
    {
        if (!OperatingSystem.IsWindows()) return Platform.FindOnPath("puttygen");
        if (Platform.FindOnPath("puttygen.exe") is { } found) return found;
        var programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PuTTY", "puttygen.exe");
        return File.Exists(programFiles) ? programFiles : null;
    }

    /// <summary>Converts a .ppk to an OpenSSH key pair next to it (asks for the passphrase in the terminal if needed).</summary>
    public string ConvertPutty(KeyInfo ppk, string puttygen)
    {
        var baseName = Path.GetFileNameWithoutExtension(ppk.PrivatePath);
        var target = PathFor(baseName);
        if (File.Exists(target)) target = PathFor(baseName + "_openssh");
        RunScript("Convert PuTTY key",
            $"{Q(puttygen)} {Q(ppk.PrivatePath)} -O private-openssh -o {Q(target)}{Platform.NewLine}" +
            $"{Q(puttygen)} {Q(ppk.PrivatePath)} -O public-openssh -o {Q(target + ".pub")}");
        return target;
    }

    /// <summary>Runs commands in a terminal via a temporary .cmd file (avoids nested quoting problems).</summary>
    private void RunScript(string title, string commands, string? cleanup = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            LinuxTerminal.Run(title, "umask 077\n" + commands + "\ncode=$?\necho\n" +
                "if [ $code -eq 0 ]; then echo Done.; else echo 'Something went wrong - see the message above.'; fi\n" +
                (cleanup is null ? "" : $"rm -f -- {Q(cleanup)}\n") + "read -rp 'Press Enter to close.'");
            return;
        }
        var script = Path.Combine(Path.GetTempPath(), $"sshmanager-{Guid.NewGuid():N}.cmd");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine(commands);
        sb.AppendLine("echo.");
        sb.AppendLine("if errorlevel 1 (echo Something went wrong - see the message above.) else (echo Done.)");
        if (cleanup is not null) sb.AppendLine($"del {Q(cleanup)} >nul 2>&1");
        sb.AppendLine("pause");
        sb.AppendLine("del \"%~f0\" >nul 2>&1 & exit");
        File.WriteAllText(script, sb.ToString(), new UTF8Encoding(false));
        cli.RunInTerminal(title, "cmd.exe", ["/c", script]);
    }

    private static string SafeComment(string comment)
        => new(comment.Where(c => !"\"%&|<>^'`".Contains(c)).ToArray());

    private static string Q(string s) => OperatingSystem.IsWindows() ? "\"" + s + "\"" : LinuxTerminal.Quote(s);
}
