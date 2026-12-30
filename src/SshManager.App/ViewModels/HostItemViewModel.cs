using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Config;
using SshManager.Core.Remote;

namespace SshManager.App.ViewModels;

public enum HostStatus { Unknown, Testing, Ok, Failed }

/// <summary>One row in the host list.</summary>
public sealed partial class HostItemViewModel : ObservableObject
{
    private readonly HostsViewModel _owner;

    public HostItemViewModel(ConfigBlock block, int order, HostsViewModel owner)
    {
        Block = block;
        Order = order;
        _owner = owner;
        LoadStatus();
    }

    public ConfigBlock Block { get; }
    public int Order { get; }

    [ObservableProperty] private HostStatus _status;
    [ObservableProperty] private string _statusText = "Not tested yet";

    public string Alias => Block.Alias;

    /// <summary>What screen readers say for this row.</summary>
    public override string ToString() => $"{Title}, {Subtitle}";

    public string Title => Block.IsMatch ? "Match " + Block.Patterns : Block.Patterns;
    public string Initial => Block.IsWildcard ? "*" : Alias.Length > 0 ? Alias[..1].ToUpperInvariant() : "?";

    public string Subtitle
    {
        get
        {
            if (Block.IsMatch) return "Conditional block — edit in Raw";
            var host = Block.Get("HostName") ?? (Block.IsWildcard ? "Defaults for matching hosts" : Block.Alias);
            var user = Block.Get("User");
            var port = Block.Get("Port");
            return (user is null ? "" : user + "@") + host + (port is null ? "" : ":" + port);
        }
    }

    // ---- device type (kept in app state, not in the ssh config) ----
    public DeviceType DeviceType
    {
        get => _owner.State.GetDeviceType(Alias);
        set
        {
            if (value == DeviceType) return;
            _owner.State.SetDeviceType(Alias, value);
            _owner.SaveState();
            OnPropertyChanged();
            OnPropertyChanged(nameof(DeviceBadge));
        }
    }

    public string? DeviceBadge => Block.IsWildcard || DeviceType == DeviceType.Any ? null : DeviceType.ToString();

    // ---- last fetched system details (in memory only) ----
    [ObservableProperty] private SystemInfo? _systemInfo;
    [ObservableProperty] private bool _isFetchingSystem;
    [ObservableProperty] private string? _systemError;

    // ---- per-host tools, created when first opened ----
    private PortsViewModel? _ports;
    private LogsViewModel? _logs;
    private SoftwareViewModel? _software;
    public PortsViewModel Ports => _ports ??= new PortsViewModel(this, _owner);
    public LogsViewModel Logs => _logs ??= new LogsViewModel(this, _owner);
    private CommandsViewModel? _commands;
    public CommandsViewModel Commands => _commands ??= new CommandsViewModel(this, _owner);
    public SoftwareViewModel Software => _software ??= new SoftwareViewModel(this, _owner);
    private ServicesViewModel? _services;
    private UpdatesViewModel? _updates;
    public ServicesViewModel Services => _services ??= new ServicesViewModel(this, _owner);
    public UpdatesViewModel Updates => _updates ??= new UpdatesViewModel(this, _owner);

    // ---------- login method ----------

    /// <summary>A password for this host is saved in Windows Credential Manager (opt-in).</summary>
    public bool HasSavedPassword => CanConnect && SshManager.Core.Tools.CredentialStore.Exists(Alias);

    public string LoginText => HasSavedPassword
        ? $"Saved password ({SshManager.Core.Tools.Platform.PasswordStore}). Key login is still tried first."
        : "Key or ssh-agent. If this server asks for a password, set up key login or save the password.";

    /// <summary>Folder Connect opens in. Kept in SSH Manager's state, not the ssh config (a RemoteCommand there would break scp/sftp and the checks).</summary>
    public string StartFolder
    {
        get => _owner.State.StartFolders.TryGetValue(Alias, out var f) ? f : "";
        set
        {
            var folder = (value ?? "").Trim();
            if (folder == StartFolder) return;
            if (folder.Length == 0) _owner.State.StartFolders.Remove(Alias);
            else _owner.State.StartFolders[Alias] = folder;
            _owner.SaveState();
            OnPropertyChanged();
        }
    }

    /// <summary>Folders from the Commands tab's site list, offered for the start folder.</summary>
    public IReadOnlyList<string> SiteFolders => _owner.State.SitesFor(Alias).Select(s => s.Folder).ToList();

    public void RefreshStartFolder()
    {
        OnPropertyChanged(nameof(StartFolder));
        OnPropertyChanged(nameof(SiteFolders));
    }

    public void RefreshLogin()
    {
        OnPropertyChanged(nameof(HasSavedPassword));
        OnPropertyChanged(nameof(LoginText));
    }

    public bool IsFavorite => !Block.IsWildcard && _owner.State.IsFavorite(Alias);
    public bool IsModified => _owner.Session.IsBlockModified(Block);
    public bool CanConnect => !Block.IsWildcard;

    /// <summary>File name when the host lives in an Include'd file, otherwise null.</summary>
    public string? SourceName
    {
        get
        {
            var source = _owner.Session.TrySourceOf(Block);
            return source is null || source.IsMain ? null : source.DisplayName;
        }
    }

    /// <summary>The host's own group: starring it keeps it there (favourites sort to the top of their group instead).</summary>
    public string GroupKey => Block.Group ?? (Block.IsWildcard ? "Defaults & patterns" : "Ungrouped");

    public int GroupOrder => Block.Group is not null ? 1 : Block.IsWildcard ? 3 : 2;

    /// <summary>0 for favourites so they lead their group.</summary>
    public int FavoriteOrder => IsFavorite ? 0 : 1;

    public bool Matches(string search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        var q = search.Trim();
        return Contains(Block.Patterns) || Contains(Block.Get("HostName")) || Contains(Block.Get("User")) || Contains(Block.Group);

        bool Contains(string? s) => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
    }

    public void SetTesting()
    {
        Status = HostStatus.Testing;
        StatusText = "Testing…";
    }

    public void LoadStatus()
    {
        if (Block.IsWildcard) { Status = HostStatus.Unknown; StatusText = ""; return; }
        if (_owner.State.LastTests.TryGetValue(Alias, out var test))
        {
            Status = test.Success ? HostStatus.Ok : HostStatus.Failed;
            StatusText = $"{(test.Success ? "Connected" : "Failed")} {test.When:g}" +
                         (test.Success ? "" : "\n" + test.Message);
        }
        else
        {
            Status = HostStatus.Unknown;
            StatusText = "Not tested yet";
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Alias));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Initial));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteOrder));
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(GroupKey));
        OnPropertyChanged(nameof(GroupOrder));
        OnPropertyChanged(nameof(DeviceType));
        OnPropertyChanged(nameof(DeviceBadge));
        if (Status != HostStatus.Testing) LoadStatus();
    }
}
