using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.Core.Config;
using SshManager.Core.Diff;
using SshManager.Core.State;
using SshManager.Core.Transfer;

namespace SshManager.App.ViewModels;

/// <summary>One host with a tick box in the Export or Import window.</summary>
public partial class TransferRow(string title, string subtitle, string group) : ObservableObject
{
    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;
    public string Group { get; } = group;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isVisible = true;

    public virtual bool CanSelect => true;
    /// <summary>False for rows that need a deliberate tick of their own: "Select all" and the group ticks skip them.</summary>
    public virtual bool CanSelectInBulk => CanSelect;

    public override string ToString() => $"{Title}, {Subtitle}";

    public bool Matches(string query) => query.Length == 0 ||
        new[] { Title, Subtitle, Group }.Any(s => s.Contains(query, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A group heading whose tick covers its rows (null = some of them).</summary>
public sealed partial class TransferGroup : ObservableObject
{
    private bool _updating;

    public TransferGroup(string name, IReadOnlyList<TransferRow> rows)
    {
        Name = name;
        Rows = rows;
        foreach (var r in rows) r.PropertyChanged += OnRowChanged;
    }

    public string Name { get; }
    public IReadOnlyList<TransferRow> Rows { get; }
    public string TickName => "All in " + Name;
    public bool IsVisible => Rows.Any(r => r.IsVisible);
    public bool CanSelect => Rows.Any(r => r.CanSelectInBulk);

    public bool? IsSelected
    {
        get
        {
            var rows = Rows.Where(r => r.CanSelect).ToList();
            int on = rows.Count(r => r.IsSelected);
            return on == 0 ? false : on == rows.Count ? true : null;
        }
        set => SetAll(value == true);
    }

    public void SetAll(bool on)
    {
        _updating = true;
        foreach (var r in Rows.Where(r => r.IsVisible && (on ? r.CanSelectInBulk : r.CanSelect))) r.IsSelected = on;
        _updating = false;
        OnPropertyChanged(nameof(IsSelected));
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TransferRow.IsVisible)) OnPropertyChanged(nameof(IsVisible));
        if (e.PropertyName == nameof(TransferRow.IsSelected) && !_updating) OnPropertyChanged(nameof(IsSelected));
    }
}

/// <summary>The searchable, grouped tick list shared by both windows.</summary>
public partial class TransferList : ObservableObject
{
    public TransferList(IEnumerable<TransferRow> rows)
    {
        Rows = rows.ToList();
        Groups = Rows.GroupBy(r => r.Group, StringComparer.OrdinalIgnoreCase).Select(g => new TransferGroup(g.Key, g.ToList())).ToList();
        foreach (var r in Rows)
            r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TransferRow.IsSelected)) OnSelectionChanged(); };
    }

    public IReadOnlyList<TransferRow> Rows { get; }
    public IReadOnlyList<TransferGroup> Groups { get; }
    public IEnumerable<TransferRow> Selected => Rows.Where(r => r.IsSelected);
    public string CountText => $"{Selected.Count()} of {Rows.Count} ticked";

    [ObservableProperty] private string _search = "";

    partial void OnSearchChanged(string value)
    {
        foreach (var r in Rows) r.IsVisible = r.Matches(value.Trim());
    }

    [RelayCommand] private void SelectAll() { foreach (var g in Groups) g.SetAll(true); }
    [RelayCommand] private void SelectNone() { foreach (var g in Groups) g.SetAll(false); }

    protected virtual void OnSelectionChanged() => OnPropertyChanged(nameof(CountText));
}

// ---------- export ----------

public sealed class ExportRow(HostItemViewModel host) : TransferRow(host.Title, host.Subtitle, host.GroupKey)
{
    public ConfigBlock Block { get; } = host.Block;
}

public sealed partial class ExportModel(IEnumerable<ExportRow> rows, string sshDirectory) : TransferList(rows)
{
    public IEnumerable<ConfigBlock> Blocks => Selected.Cast<ExportRow>().Select(r => r.Block);

    [ObservableProperty] private bool _asConfig;
    [ObservableProperty] private bool _includeBasics = true;
    [ObservableProperty] private bool _includeCommands = true;
    [ObservableProperty] private bool _includeTunnels = true;

    public ExportOptions Options => new(IncludeBasics, IncludeCommands, IncludeTunnels);

    /// <summary>Key files the ticked hosts use, which the other PC needs too.</summary>
    public string KeyFilesText
    {
        get
        {
            var keys = HostExporter.KeyFiles(Blocks, sshDirectory);
            return keys.Count == 0 ? "" : "Key files the other PC will need: " + string.Join(", ", keys);
        }
    }

    public string? Validate() => Selected.Any() ? null : "Tick at least one host.";

    protected override void OnSelectionChanged()
    {
        base.OnSelectionChanged();
        OnPropertyChanged(nameof(KeyFilesText));
    }
}

// ---------- import ----------

public sealed partial class ImportRow : TransferRow
{
    public const int Skip = 0, NewName = 1, ReplaceMine = 2;
    private readonly bool _addsExtras;

    public ImportRow(ImportEntry entry, ConfigBlock? existing, ImportStatus status, bool addsExtras, IReadOnlyList<string> missingKeys, string suggestedName)
        : base(entry.Block.IsMatch ? "Match " + entry.Block.Patterns : entry.Block.Patterns, Describe(entry.Block),
               entry.Block.Group ?? (entry.Block.IsWildcard ? "Defaults & patterns" : "Ungrouped"))
    {
        Entry = entry;
        Existing = existing;
        Status = status;
        _addsExtras = addsExtras;
        _name = suggestedName;
        var notes = entry.Notices.Concat(missingKeys.Select(k => "Key file not on this PC: " + k)).ToList();
        Notes = string.Join("\n", notes);
        RiskText = string.Join("\n", entry.Risks);
        Differences = status == ImportStatus.NameTaken ? TextDiff.Compute(Text(existing!), Text(entry.Block), 100) : [];
        IsSelected = CanSelectInBulk;
    }

    public ImportEntry Entry { get; }
    public ConfigBlock? Existing { get; }
    public ImportStatus Status { get; }
    public string Notes { get; }
    public string RiskText { get; }
    public IReadOnlyList<DiffLine> Differences { get; }
    public string ExtrasText => Entry.Extras.IsEmpty ? "" : "With: " + Entry.Extras.Summary;

    public bool IsNameTaken => Status == ImportStatus.NameTaken;
    /// <summary>Match sections have no name, and a pattern like * is not one to change.</summary>
    public bool CanRename => IsNameTaken && !Entry.Block.IsWildcard;
    public string StatusText => Status switch
    {
        ImportStatus.New => "New",
        ImportStatus.Same => _addsExtras ? "Same host, adds extras" : "Same as yours",
        _ => $"Name already used{(Existing!.Patterns == Entry.Block.Patterns ? "" : " by " + Existing.Patterns)}",
    };

    public override bool CanSelect => Status != ImportStatus.Same || _addsExtras;
    public override bool CanSelectInBulk => Status == ImportStatus.New && Entry.Risks.Count == 0 && !Entry.AffectsOtherHosts;

    [ObservableProperty] private string _name;
    [ObservableProperty] private int _choice;
    public bool IsRenaming => Choice == NewName;

    partial void OnChoiceChanged(int value)
    {
        IsSelected = value != Skip;
        OnPropertyChanged(nameof(IsRenaming));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // The tick and the drop-down say the same thing, so keep them together.
        if (e.PropertyName != nameof(IsSelected) || !IsNameTaken) return;
        if (!IsSelected) Choice = Skip;
        else if (Choice == Skip) Choice = CanRename ? NewName : ReplaceMine;
    }

    public ImportChoice ToChoice() => Status switch
    {
        ImportStatus.New => new ImportChoice(Entry, ImportAction.Add, Entry.Block.Patterns, null),
        ImportStatus.Same => new ImportChoice(Entry, ImportAction.ExtrasOnly, "", Existing),
        _ => Choice == ReplaceMine
            ? new ImportChoice(Entry, ImportAction.Replace, "", Existing)
            : new ImportChoice(Entry, ImportAction.Add, Name.Trim(), Existing),
    };

    private static string Describe(ConfigBlock b)
    {
        if (b.IsMatch) return "Conditional block";
        var host = b.Get("HostName") ?? (b.IsWildcard ? "Defaults for matching hosts" : b.Alias);
        return (b.Get("User") is { } u ? u + "@" : "") + host + (b.Get("Port") is { } p ? ":" + p : "");
    }

    private static string Text(ConfigBlock b) => string.Join("\n", b.AllLines.Select(l => l.Raw)).TrimEnd() + "\n";
}

public sealed partial class ImportModel(IEnumerable<ImportRow> rows, IReadOnlyList<string> notes, bool hasExtras) : TransferList(rows)
{
    public string NotesText { get; } = string.Join("\n", notes);
    public bool HasExtras { get; } = hasExtras;
    [ObservableProperty] private bool _withExtras = true;

    public IReadOnlyList<ImportChoice> Choices => Selected.Cast<ImportRow>().Select(r => r.ToChoice())
        .Where(c => c.Action != ImportAction.ExtrasOnly || WithExtras).ToList();
}
