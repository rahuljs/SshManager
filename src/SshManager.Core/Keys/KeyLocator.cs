using System.Text;

namespace SshManager.Core.Keys;

/// <summary>Finds private key files in ~/.ssh by their PEM/OpenSSH header (never reads past it).</summary>
public static class KeyLocator
{
    public static IReadOnlyList<string> ListPrivateKeys(string sshDirectory)
    {
        if (!Directory.Exists(sshDirectory)) return [];

        var keys = new List<string>();
        foreach (var file in Directory.EnumerateFiles(sshDirectory))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) || name.Contains("sync-conflict")) continue;
            if (LooksLikePrivateKey(file)) keys.Add("~/.ssh/" + name);
        }
        keys.Sort(StringComparer.OrdinalIgnoreCase);
        return keys;
    }

    private static bool LooksLikePrivateKey(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var buffer = new byte[64];
            int read = stream.Read(buffer, 0, buffer.Length);
            var head = Encoding.ASCII.GetString(buffer, 0, read);
            return head.StartsWith("-----BEGIN", StringComparison.Ordinal) && head.Contains("PRIVATE KEY");
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
