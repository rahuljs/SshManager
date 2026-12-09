using System.Text;
using SshManager.Core.Tools;

namespace SshManager.Core.Config;

public sealed class ConfigChangedOnDiskException()
    : Exception("The config file was changed by another program since it was loaded.");

public sealed record SaveResult(bool Success, string? Error, string? BackupPath);

/// <summary>Loads and safely saves an ssh_config file: backup, validate with ssh, atomic replace.</summary>
public sealed class ConfigFileService
{
    private DateTime? _loadedWriteTimeUtc;

    public ConfigFileService(string? configPath = null)
    {
        ConfigPath = Path.GetFullPath(configPath ?? DefaultPath);
    }

    public static string DefaultSshDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
    public static string DefaultPath => Path.Combine(DefaultSshDirectory, "config");

    /// <summary>Text as last loaded or saved; compare with the document to know if it is dirty.</summary>
    public string SavedText { get; private set; } = "";

    public string ConfigPath { get; }
    public string Directory => Path.GetDirectoryName(ConfigPath)!;

    /// <summary>Path to pass to ssh with -F, or null when using ssh's default (~/.ssh/config).</summary>
    public string? SshFlagPath => string.Equals(ConfigPath, Path.GetFullPath(DefaultPath), StringComparison.OrdinalIgnoreCase) ? null : ConfigPath;

    public SshConfigDocument Load()
    {
        if (!File.Exists(ConfigPath))
        {
            _loadedWriteTimeUtc = null;
            SavedText = "";
            return SshConfigDocument.Parse("");
        }

        var bytes = File.ReadAllBytes(ConfigPath);
        _loadedWriteTimeUtc = File.GetLastWriteTimeUtc(ConfigPath);
        // GetString keeps a BOM as U+FEFF, which the document preserves.
        SavedText = Encoding.UTF8.GetString(bytes);
        return SshConfigDocument.Parse(SavedText);
    }

    public bool ChangedOnDisk()
    {
        bool exists = File.Exists(ConfigPath);
        if (_loadedWriteTimeUtc is null) return exists;
        return !exists || File.GetLastWriteTimeUtc(ConfigPath) != _loadedWriteTimeUtc;
    }

    public async Task<SaveResult> SaveAsync(SshConfigDocument doc, OpenSshCli cli, BackupService backups, bool force = false)
    {
        if (!force && ChangedOnDisk()) throw new ConfigChangedOnDiskException();

        System.IO.Directory.CreateDirectory(Directory);
        var temp = ConfigPath + ".sshmanager.tmp";
        var text = doc.ToText();
        await File.WriteAllTextAsync(temp, text, new UTF8Encoding(false));

        try
        {
            var check = await cli.ValidateConfigAsync(temp);
            if (!check.Success)
                return new SaveResult(false, "ssh rejected the config:\n" + check.Message.Replace(temp, "config"), null);

            string? backup = File.Exists(ConfigPath) ? backups.Create(ConfigPath) : null;

            if (File.Exists(ConfigPath)) File.Replace(temp, ConfigPath, destinationBackupFileName: null);
            else File.Move(temp, ConfigPath);

            _loadedWriteTimeUtc = File.GetLastWriteTimeUtc(ConfigPath);
            SavedText = text;
            return new SaveResult(true, null, backup);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Writes the in-memory document next to the real config so ssh -G can read unsaved edits.</summary>
    public async Task<string> WritePreviewAsync(SshConfigDocument doc)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = $"{ConfigPath}.sshmanager-preview-{Guid.NewGuid():N}.tmp"; // unique: tests can run in parallel
        await File.WriteAllTextAsync(path, doc.ToText(), new UTF8Encoding(false));
        return path;
    }
}
