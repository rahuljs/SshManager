using System.Text.RegularExpressions;
using SshManager.Core.Config;

namespace SshManager.Core.Import;

public sealed record PuttySession(string SessionName, string HostName, string? User, int Port, string? KeyFile)
{
    public bool UsesPuttyKey => KeyFile?.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// Maps PuTTY saved sessions (registry values) to ssh_config hosts. Registry reading lives in
/// the app; this part is pure so it can be tested.
/// </summary>
public static partial class PuttyImporter
{
    [GeneratedRegex(@"[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeAliasChars();

    /// <summary>Null for non-SSH sessions, the "Default Settings" entry, or sessions without a host.</summary>
    public static PuttySession? Map(string registryKeyName, IReadOnlyDictionary<string, object?> values)
    {
        var name = Uri.UnescapeDataString(registryKeyName);
        if (name.Equals("Default Settings", StringComparison.OrdinalIgnoreCase)) return null;

        var protocol = values.GetValueOrDefault("Protocol") as string ?? "ssh";
        if (!protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase)) return null;

        var host = (values.GetValueOrDefault("HostName") as string)?.Trim();
        if (string.IsNullOrEmpty(host)) return null;

        string? user = (values.GetValueOrDefault("UserName") as string)?.Trim();
        if (host.Contains('@'))
        {
            user ??= host[..host.LastIndexOf('@')];
            host = host[(host.LastIndexOf('@') + 1)..];
        }

        int port = values.GetValueOrDefault("PortNumber") is int p && p > 0 ? p : 22;
        var key = (values.GetValueOrDefault("PublicKeyFile") as string)?.Trim();

        return new PuttySession(name, host, string.IsNullOrEmpty(user) ? null : user, port, string.IsNullOrEmpty(key) ? null : key);
    }

    public static string SuggestAlias(string sessionName)
    {
        var alias = UnsafeAliasChars().Replace(sessionName.Trim(), "-").Trim('-');
        return alias.Length == 0 ? "putty-host" : alias;
    }

    /// <summary>
    /// The IdentityFile to use: an OpenSSH key as-is, or for a .ppk the converted key with the
    /// same name in the ssh folder if it exists. Null when there is nothing usable yet.
    /// </summary>
    public static string? ResolveKey(PuttySession session, string sshDirectory)
    {
        if (session.KeyFile is null) return null;
        if (!session.UsesPuttyKey) return session.KeyFile;
        var converted = Path.Combine(sshDirectory, Path.GetFileNameWithoutExtension(session.KeyFile));
        return File.Exists(converted) ? "~/.ssh/" + Path.GetFileName(converted) : null;
    }

    public static ConfigBlock AddToDocument(SshConfigDocument doc, PuttySession session, string alias, string? identityFile, string group = "PuTTY")
    {
        var block = doc.AddHost(alias, group);
        block.Set("HostName", session.HostName, doc.NewLine);
        block.Set("User", session.User, doc.NewLine);
        if (session.Port != 22) block.Set("Port", session.Port.ToString(), doc.NewLine);
        block.Set("IdentityFile", identityFile, doc.NewLine);
        return block;
    }
}
