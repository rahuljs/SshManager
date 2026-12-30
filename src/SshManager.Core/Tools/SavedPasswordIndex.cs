using System.Text;

namespace SshManager.Core.Tools;

/// <summary>
/// Linux only: the names (never the passwords) of hosts with a saved password. The app asks "does this host have one?"
/// for every row; answering from this list avoids an unlock-your-keyring prompt at startup.
/// </summary>
public sealed class SavedPasswordIndex(string path)
{
    private static readonly object Gate = new();

    public static SavedPasswordIndex Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SshManager", "saved-passwords.txt"));

    public bool Contains(string target) { lock (Gate) return Read().Contains(target); }
    public void Add(string target) => Change(s => s.Add(target));
    public void Remove(string target) => Change(s => s.Remove(target));

    private void Change(Func<SortedSet<string>, bool> change)
    {
        lock (Gate)
        {
            var set = Read();
            if (!change(set)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllLines(temp, set, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
    }

    private SortedSet<string> Read()
    {
        try { return File.Exists(path) ? new(File.ReadAllLines(path).Where(l => l.Length > 0), StringComparer.Ordinal) : new(StringComparer.Ordinal); }
        catch (IOException) { return new(StringComparer.Ordinal); }
    }
}
