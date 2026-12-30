using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Config;
using SshManager.Core.Tools;

namespace SshManager.App.Services;

/// <summary>One config file on disk and its in-memory document.</summary>
public sealed class ConfigSource(ConfigFileService file, bool isMain)
{
    public ConfigFileService File { get; } = file;
    public bool IsMain { get; } = isMain;
    public SshConfigDocument Document { get; internal set; } = SshConfigDocument.Parse("");

    /// <summary>The last saved version, used to tell which hosts have unsaved edits.</summary>
    public SshConfigDocument SavedDocument { get; private set; } = SshConfigDocument.Parse("");

    public string DisplayName => Path.GetFileName(File.ConfigPath);
    public string FilePath => File.ConfigPath;
    public bool IsDirty => Document.ToText() != File.SavedText;

    internal void Load()
    {
        Document = File.Load();
        MarkSaved();
    }

    internal void MarkSaved() => SavedDocument = SshConfigDocument.Parse(File.SavedText);
}

/// <summary>
/// The open config (main file plus included files), with undo/redo and safe saving.
/// Undo snapshots are the full text of every file: the parser is lossless, so restoring
/// a snapshot is just re-parsing it.
/// </summary>
public sealed partial class ConfigSession : ObservableObject
{
    private readonly List<Dictionary<string, string>> _history = new();
    /// <summary>What each history step also changed outside the config (null for most); parallel to <see cref="_history"/>.</summary>
    private readonly List<StepEffect?> _effects = new();
    private readonly BackupService _backups = new();
    private int _index = -1;
    /// <summary>The history step that matches the files on disk.</summary>
    private int _savedIndex = -1;

    /// <summary>A change kept outside the ssh config that must follow undo, redo and "discard changes".</summary>
    public sealed record StepEffect(Action Undo, Action Redo);

    public ConfigSession(string? configPath, string sshDirectory, OpenSshCli cli)
    {
        SshDirectory = sshDirectory;
        Cli = cli;
        Main = new ConfigSource(new ConfigFileService(configPath), isMain: true);
        Sources = [Main];
    }

    public string SshDirectory { get; }
    public OpenSshCli Cli { get; }
    public ConfigSource Main { get; }
    public IReadOnlyList<ConfigSource> Sources { get; private set; }
    public string? SshFlagPath => Main.File.SshFlagPath;
    public int HistoryIndex => _index;

    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;

    /// <summary>Documents were replaced (load, reload, undo, redo): rebuild anything holding blocks.</summary>
    public event EventHandler? Reloaded;

    /// <summary>Something was edited (or undone).</summary>
    public event EventHandler? Changed;

    public IEnumerable<(ConfigSource Source, ConfigBlock Block)> AllBlocks
        => Sources.SelectMany(s => s.Document.Blocks.Select(b => (s, b)));

    public void Load()
    {
        RevertUnsavedEffects();
        Main.Load();
        var sources = new List<ConfigSource> { Main };
        foreach (var path in IncludeResolver.Resolve(Main.Document, SshDirectory, Main.File.ConfigPath))
        {
            var source = new ConfigSource(new ConfigFileService(path), isMain: false);
            source.Load();
            sources.Add(source);
        }
        Sources = sources;

        _history.Clear();
        _history.Add(Snapshot());
        _effects.Clear();
        _effects.Add(null);
        _index = _savedIndex = 0;
        UpdateFlags();
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Records the current state as one undo step. Call after every edit.</summary>
    /// <param name="effect">Something already done outside the config that belongs to this step.</param>
    public void Commit(StepEffect? effect = null)
    {
        var snapshot = Snapshot();
        if (effect is null && _index >= 0 && SameSnapshot(snapshot, _history[_index])) { UpdateFlags(); return; }

        if (_index < _history.Count - 1)
        {
            _history.RemoveRange(_index + 1, _history.Count - _index - 1);
            _effects.RemoveRange(_index + 1, _effects.Count - _index - 1);
            _savedIndex = Math.Min(_savedIndex, _index);
        }
        _history.Add(snapshot);
        _effects.Add(effect);
        if (_history.Count > 200)
        {
            _history.RemoveAt(0);
            _effects.RemoveAt(0);
            _savedIndex = Math.Max(0, _savedIndex - 1);
        }
        _index = _history.Count - 1;
        UpdateFlags();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (_index <= 0) return;
        _effects[_index]?.Undo();
        _index--;
        Restore(_history[_index]);
    }

    public void Redo()
    {
        if (_index >= _history.Count - 1) return;
        _index++;
        _effects[_index]?.Redo();
        Restore(_history[_index]);
    }

    /// <summary>Takes back outside changes of steps that were never saved (before a reload, or when closing without saving).</summary>
    public void RevertUnsavedEffects()
    {
        for (int i = _index; i > _savedIndex; i--) _effects[i]?.Undo();
        for (int i = _index + 1; i <= _savedIndex; i++) _effects[i]?.Redo();
        _savedIndex = _index;
    }

    private void Restore(Dictionary<string, string> snapshot)
    {
        foreach (var source in Sources)
            if (snapshot.TryGetValue(source.FilePath, out var text)) source.Document = SshConfigDocument.Parse(text);
        UpdateFlags();
        Reloaded?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Dictionary<string, string> Snapshot()
        => Sources.ToDictionary(s => s.FilePath, s => s.Document.ToText(), StringComparer.OrdinalIgnoreCase);

    private static bool SameSnapshot(Dictionary<string, string> a, Dictionary<string, string> b)
        => a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private void UpdateFlags()
    {
        IsDirty = Sources.Any(s => s.IsDirty);
        if (!IsDirty) _savedIndex = _index;
        CanUndo = _index > 0;
        CanRedo = _index < _history.Count - 1;
    }

    public ConfigSource SourceOf(ConfigBlock block)
        => TrySourceOf(block) ?? throw new InvalidOperationException("Host is no longer in any config file.");

    /// <summary>Null when the block was removed (rows are rebuilt right after structural edits).</summary>
    public ConfigSource? TrySourceOf(ConfigBlock block)
        => Sources.FirstOrDefault(s => s.Document.Blocks.Contains(block));

    public bool IsBlockModified(ConfigBlock block)
    {
        var source = TrySourceOf(block);
        if (source is null) return false;
        var saved = SavedTwin(source, block);
        // Blank separator lines added after a block (e.g. when a host is appended) don't count as an edit.
        return saved is null ||
               source.SavedDocument.BlockToText(saved).TrimEnd() != source.Document.BlockToText(block).TrimEnd();
    }

    /// <summary>True when the host exists in the saved file, so "discard changes" has something to go back to.</summary>
    public bool HasSavedVersion(ConfigBlock block)
        => TrySourceOf(block) is { } source && SavedTwin(source, block) is not null;

    /// <summary>Puts one host back to its saved text. Returns the new block, or null if it was never saved.</summary>
    public ConfigBlock? DiscardBlock(ConfigBlock block)
    {
        var source = SourceOf(block);
        var saved = SavedTwin(source, block);
        if (saved is null) return null;
        var restored = source.Document.ReplaceBlock(block, source.SavedDocument.BlockToText(saved));
        Commit();
        return restored;
    }

    private static ConfigBlock? SavedTwin(ConfigSource source, ConfigBlock block)
        => source.SavedDocument.Blocks.FirstOrDefault(b => b.IsMatch == block.IsMatch && b.Patterns == block.Patterns);

    public bool AliasTaken(string alias, ConfigBlock? except)
        => AllBlocks.Any(x => x.Block != except && !x.Block.IsMatch &&
            x.Block.Patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Contains(alias, StringComparer.OrdinalIgnoreCase));

    public bool ChangedOnDisk() => Sources.Any(s => s.File.ChangedOnDisk());

    public sealed record SaveOutcome(bool Success, string Message);

    public async Task<SaveOutcome> SaveAsync(bool force)
    {
        var backups = new List<string>();
        foreach (var source in Sources.Where(s => s.IsDirty))
        {
            var result = await source.File.SaveAsync(source.Document, Cli, _backups, force);
            if (!result.Success)
            {
                UpdateFlags();
                return new SaveOutcome(false, $"{source.DisplayName}: {result.Error}");
            }
            source.MarkSaved();
            if (result.BackupPath is not null) backups.Add(Path.GetFileName(result.BackupPath));
        }

        UpdateFlags();
        Changed?.Invoke(this, EventArgs.Empty);
        return new SaveOutcome(true, backups.Count == 0 ? "Saved." : "Saved. Backup: " + string.Join(", ", backups));
    }

    /// <summary>Writes unsaved edits of the main file to a temp file so ssh -G / Test can use them.</summary>
    public Task<string> WritePreviewAsync() => Main.File.WritePreviewAsync(Main.Document);
}
