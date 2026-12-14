using SshManager.Core.Config;

namespace SshManager.Core.Keys;

/// <param name="PrivatePath">Full path of the private key to install.</param>
/// <param name="Name">File name relative to the .ssh folder (for generating), or null if it lives elsewhere.</param>
/// <param name="Generate">The key does not exist yet: create it (ed25519, no passphrase).</param>
/// <param name="RebuildPublic">The private key exists but its .pub is missing.</param>
public sealed record KeyChoice(string PrivatePath, string? Name, bool Generate, bool RebuildPublic, string? Problem = null);

/// <summary>
/// Picks the key for "Set up key login" so that no config change is needed afterwards:
/// the host's own IdentityFile if it has one (created if missing), otherwise ~/.ssh/id_ed25519,
/// which ssh tries automatically.
/// </summary>
public static class KeyLoginSetup
{
    public const string DefaultKey = "id_ed25519";

    public static KeyChoice Choose(string? identityFile, string sshDirectory, Func<string, bool> exists)
    {
        if (!string.IsNullOrWhiteSpace(identityFile))
        {
            var path = HostValidator.ExpandPath(identityFile.Trim(), sshDirectory);
            if (exists(path)) return new KeyChoice(path, NameIn(path, sshDirectory), false, !exists(path + ".pub"));
            var name = NameIn(path, sshDirectory);
            return name is null
                ? new KeyChoice(path, null, false, false, $"The host's key {identityFile} does not exist and is outside the .ssh folder. Pick another key on the Settings tab.")
                : new KeyChoice(path, name, true, false);
        }

        var defaultPath = Path.Combine(sshDirectory, DefaultKey);
        return exists(defaultPath)
            ? new KeyChoice(defaultPath, DefaultKey, false, !exists(defaultPath + ".pub"))
            : new KeyChoice(defaultPath, DefaultKey, true, false);
    }

    /// <summary>Plain file name if the key sits directly in the .ssh folder.</summary>
    private static string? NameIn(string path, string sshDirectory)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        return dir is not null && string.Equals(dir.TrimEnd('\\', '/'), Path.GetFullPath(sshDirectory).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(path)
            : null;
    }
}
