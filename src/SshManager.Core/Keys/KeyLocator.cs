using System.Text;

namespace SshManager.Core.Keys;

/// <summary>Finds private key files in ~/.ssh by their PEM/OpenSSH header (never reads past it).</summary>
public static class KeyLocator
{
    /// <summary>Keys as ssh_config paths (<c>~/.ssh/name</c>) for the IdentityFile picker.</summary>
    public static IReadOnlyList<string> ListPrivateKeys(string sshDirectory)
        => ListPrivateKeyPaths(sshDirectory).Select(p => "~/.ssh/" + Path.GetFileName(p)).ToList();

    public static IReadOnlyList<string> ListPrivateKeyPaths(string sshDirectory)
    {
        if (!Directory.Exists(sshDirectory)) return [];

        var keys = new List<string>();
        foreach (var file in Directory.EnumerateFiles(sshDirectory))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) || name.Contains("sync-conflict")) continue;
            if (LooksLikePrivateKey(file)) keys.Add(Path.GetFullPath(file));
        }
        keys.Sort(StringComparer.OrdinalIgnoreCase);
        return keys;
    }

    public static IReadOnlyList<string> ListPuttyKeys(string sshDirectory)
        => Directory.Exists(sshDirectory)
            ? Directory.GetFiles(sshDirectory, "*.ppk").Where(f => !f.Contains("sync-conflict")).OrderBy(f => f).ToList()
            : [];

    public static string? ReadHeader(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var buffer = new byte[64];
            int read = stream.Read(buffer, 0, buffer.Length);
            return Encoding.ASCII.GetString(buffer, 0, read);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool LooksLikePrivateKey(string file)
        => ReadHeader(file) is { } head && head.StartsWith("-----BEGIN", StringComparison.Ordinal) && head.Contains("PRIVATE KEY");
}
