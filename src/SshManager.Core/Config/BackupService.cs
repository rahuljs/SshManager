namespace SshManager.Core.Config;

/// <summary>Timestamped copies next to the config, e.g. <c>config.bak-20261209-143000</c>.</summary>
public sealed class BackupService
{
    public string Create(string path)
    {
        var target = $"{path}.bak-{DateTime.Now:yyyyMMdd-HHmmss}";
        int n = 1;
        while (File.Exists(target)) target = $"{path}.bak-{DateTime.Now:yyyyMMdd-HHmmss}-{n++}";
        File.Copy(path, target);
        return target;
    }

    public IReadOnlyList<string> List(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, name + ".bak-*").OrderByDescending(f => f).ToList();
    }
}
