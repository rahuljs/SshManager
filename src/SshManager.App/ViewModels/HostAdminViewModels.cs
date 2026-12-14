using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.Core.Remote;

namespace SshManager.App.ViewModels;

// ======================= Services =======================

public sealed partial class ServicesViewModel : ObservableObject
{
    private readonly HostItemViewModel _host;
    private readonly HostsViewModel _owner;

    public ServicesViewModel(HostItemViewModel host, HostsViewModel owner)
    {
        _host = host;
        _owner = owner;
        View = CollectionViewSource.GetDefaultView(Services);
        View.Filter = o => o is ServiceInfo s && Matches(s);
    }

    public ObservableCollection<ServiceInfo> Services { get; } = new();
    public ICollectionView View { get; }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _hasResults;
    [ObservableProperty] private string? _privilegeNote;
    [ObservableProperty] private bool _canAdminister;
    [ObservableProperty] private bool _isWindows;
    private bool _isRoot;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _importantOnly = true;

    partial void OnSearchChanged(string value) => View.Refresh();
    partial void OnImportantOnlyChanged(bool value) => View.Refresh();

    private bool Matches(ServiceInfo s)
    {
        if (Search.Length > 0)
            return s.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || s.Description.Contains(Search, StringComparison.OrdinalIgnoreCase);
        return !ImportantOnly || s.IsImportant || s.IsFailed;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = null;
        try
        {
            var run = await _owner.RunRemoteAsync(_host, ServicesProbe.LinuxScript, ServicesProbe.WindowsScript, TimeSpan.FromSeconds(45));
            if (!run.Ok) { Error = run.Error; return; }
            var report = ServicesProbe.Parse(run.Output);
            Services.Clear();
            foreach (var s in report.Services) Services.Add(s);
            HasResults = true;
            IsWindows = report.Init == "windows";
            _isRoot = report.Privilege.IsRoot;
            CanAdminister = report.Privilege.CanAdminister && report.Init is "systemd" or "windows" && (report.Privilege.IsRoot || !IsWindows);
            PrivilegeNote = IsWindows && !report.Privilege.IsRoot
                ? "This login is not an administrator, so services can be viewed but not changed."
                : report.Privilege.Explain;
            if (report.Init == "none") Error = "No service manager found (systemd or service). Containers and shared hosting often hide it.";
            else if (report.Init == "sysv") PrivilegeNote += " This server does not use systemd; start/stop is available only for systemd and Windows.";

            int failed = report.Services.Count(s => s.IsFailed);
            int running = report.Services.Count(s => s.IsRunning);
            Summary = $"{report.Services.Count} services · {running} running" + (failed > 0 ? $" · {failed} failed" : "") + $" · {DateTime.Now:HH:mm}";
            if (ImportantOnly && !report.Services.Any(Matches)) ImportantOnly = false;
            View.Refresh();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand] private void Start(ServiceInfo? s) => Act(s, ServiceAction.Start);
    [RelayCommand] private void Stop(ServiceInfo? s) => Act(s, ServiceAction.Stop);
    [RelayCommand] private void Restart(ServiceInfo? s) => Act(s, ServiceAction.Restart);

    private void Act(ServiceInfo? s, ServiceAction action)
    {
        if (s is null || !CanAdminister) return;
        if (!ServicesProbe.IsSafeName(s.Name)) { Error = $"Refusing to act on an unusual service name: {s.Name}"; return; }

        var verb = action.ToString().ToLowerInvariant();
        bool risky = action != ServiceAction.Start && IsLifeline(s.Name);
        var message = $"{action} {s.DisplayName} on {_host.Alias}?\n\nA terminal opens and runs it" +
                      (IsWindows ? " as administrator." : " with sudo — type your password there.") +
                      (action == ServiceAction.Stop ? "\nWebsites or apps that need this service stop working until it is started again." : "") +
                      (risky ? "\n\n⚠ This is the service you connect through (or the firewall). If it does not come back you may be locked out of the server." : "");
        if (!_owner.Dialogs.Confirm($"{action} service", message, action.ToString(), danger: action == ServiceAction.Stop || risky)) return;

        var command = IsWindows
            ? ServicesProbe.WindowsCommand(s, action)
            : ServicesProbe.LinuxCommand(s, action, isRoot: _isRoot);
        _owner.RunOnServer(_host, $"{verb} {s.DisplayName}", command, $"SSH Manager: {verb} {s.DisplayName} on {_host.Alias}");
    }

    private static bool IsLifeline(string name)
        => name.StartsWith("ssh", StringComparison.OrdinalIgnoreCase) || name.Contains("firewall", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("ufw", StringComparison.OrdinalIgnoreCase) || name.StartsWith("network", StringComparison.OrdinalIgnoreCase)
           || name.Equals("WinRM", StringComparison.OrdinalIgnoreCase);
}

// ======================= Updates =======================

public sealed partial class UpdatesViewModel(HostItemViewModel host, HostsViewModel owner) : ObservableObject
{
    public ObservableCollection<PendingUpdate> Updates { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _hasResults;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string? _problem;
    [ObservableProperty] private bool _rebootRequired;
    [ObservableProperty] private string _emptyText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall), nameof(CanSecurityOnly), nameof(CanRefreshList), nameof(CanReboot))]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand), nameof(UpdateSecurityCommand), nameof(UpdatePackageCommand), nameof(RefreshListCommand), nameof(RebootCommand))]
    private UpdatesReport? _report;

    public bool CanInstall => Report?.CanInstall == true;
    public bool CanSecurityOnly => CanInstall && UpdatesProbe.SupportsSecurityOnly(Report!) && Report!.SecurityCount > 0;
    public bool CanRefreshList => Report is not null && UpdatesProbe.RefreshCommand(Report) is not null;
    public bool CanReboot => Report is { RebootRequired: true } r && r.Privilege.CanAdminister && r.Manager != "windows";

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = null;
        try
        {
            var windows = host.DeviceType == DeviceType.Windows;
            var run = await owner.RunRemoteAsync(host, UpdatesProbe.LinuxScript, UpdatesProbe.WindowsScript, TimeSpan.FromSeconds(windows ? 240 : 90));
            if (!run.Ok) { Error = run.Error; return; }
            var report = UpdatesProbe.Parse(run.Output);
            Report = report;
            Updates.Clear();
            foreach (var u in report.Updates) Updates.Add(u);
            HasResults = true;
            RebootRequired = report.RebootRequired;
            Problem = report.Problem;
            EmptyText = report.Problem is null ? "Nothing to update — this server is up to date." : "No update list available from this account.";

            Summary = report.Updates.Count == 0
                ? (report.Problem is null ? "Up to date" : "Could not check")
                : $"{report.Updates.Count} update{(report.Updates.Count == 1 ? "" : "s")}" + (report.SecurityCount > 0 ? $" · {report.SecurityCount} security" : "");
            Summary += $" · {report.Manager} · {DateTime.Now:HH:mm}";

            var notes = new List<string>();
            if (report.ListRefreshed is { } at)
            {
                var age = DateTime.Now - at;
                notes.Add($"Package list last downloaded {Ago(age)}" + (age.TotalDays > 7 ? " — refresh it for an accurate count." : "."));
            }
            notes.Add(report.Manager == "windows"
                ? "Windows updates are listed only: Windows does not allow installing them over SSH. Install them on the server (Settings ▸ Windows Update) or with your management tool."
                : report.Privilege.Explain);
            Note = string.Join(" ", notes);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string Ago(TimeSpan t) => t.TotalMinutes < 90 ? $"{Math.Max(1, (int)t.TotalMinutes)} min ago"
        : t.TotalHours < 36 ? $"{(int)t.TotalHours} h ago" : $"{(int)t.TotalDays} days ago";

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private void UpdateAll()
    {
        var cmd = UpdatesProbe.InstallCommand(Report!);
        if (cmd is null) return;
        if (!owner.Dialogs.Confirm("Install updates",
                $"Install all {Updates.Count} pending update(s) on {host.Alias}?\n\nA terminal opens and runs:\n{cmd}\n\n" +
                "The package manager shows exactly what will change and asks you to confirm before installing. " +
                "Services such as the web server may restart briefly.", "Open terminal")) return;
        owner.RunOnServer(host, "Install updates", cmd, $"SSH Manager: installing updates on {host.Alias}");
    }

    [RelayCommand(CanExecute = nameof(CanSecurityOnly))]
    private void UpdateSecurity()
    {
        var cmd = UpdatesProbe.InstallCommand(Report!, securityOnly: true);
        if (cmd is null) return;
        if (!owner.Dialogs.Confirm("Install security updates",
                $"Install the {Report!.SecurityCount} security update(s) on {host.Alias}?\n\nA terminal opens and runs:\n{cmd}\n\nYou confirm the package list there.", "Open terminal")) return;
        owner.RunOnServer(host, "Security updates", cmd, $"SSH Manager: installing security updates on {host.Alias}");
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private void UpdatePackage(PendingUpdate? update)
    {
        if (update is null || Report is null) return;
        string? cmd;
        try { cmd = UpdatesProbe.InstallCommand(Report, update.Name); }
        catch (ArgumentException ex) { Error = ex.Message; return; }
        if (cmd is null) return;
        if (!owner.Dialogs.Confirm("Update package", $"Update {update.Name} ({update.VersionText}) on {host.Alias}?\n\nA terminal opens and runs:\n{cmd}", "Open terminal")) return;
        owner.RunOnServer(host, "Update " + update.Name, cmd, $"SSH Manager: updating {update.Name} on {host.Alias}");
    }

    [RelayCommand(CanExecute = nameof(CanRefreshList))]
    private void RefreshList()
    {
        var cmd = UpdatesProbe.RefreshCommand(Report!);
        if (cmd is null) return;
        owner.RunOnServer(host, "Refresh package list", cmd, $"SSH Manager: downloading the latest package lists on {host.Alias} (installs nothing)");
    }

    [RelayCommand(CanExecute = nameof(CanReboot))]
    private void Reboot()
    {
        if (!owner.Dialogs.Confirm("Reboot server",
                $"Reboot {host.Alias} in 1 minute?\n\nEverything on the server (websites, databases, SSH) is offline until it starts again, usually 1–5 minutes. " +
                "You can cancel within the minute with: sudo shutdown -c", "Reboot", danger: true)) return;
        owner.RunOnServer(host, "Reboot", UpdatesProbe.RebootCommand(Report!), $"SSH Manager: scheduling a reboot of {host.Alias} in 1 minute");
    }
}

// ======================= Dashboard =======================

public enum DashboardStatus { NotChecked, Checking, Ok, Info, Warning, Critical, Unreachable }

public sealed partial class DashboardRow(HostItemViewModel host) : ObservableObject
{
    public HostItemViewModel Host { get; } = host;
    public string Alias => Host.Alias;
    public string Subtitle => Host.Subtitle;
    public string? Group => Host.Block.Group;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(Rank))]
    private DashboardStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Issues), nameof(UptimeText), nameof(CpuText), nameof(MemoryText), nameof(DiskText),
        nameof(UpdatesText), nameof(CpuPercent), nameof(MemoryPercent), nameof(DiskPercent), nameof(HasHealth))]
    private HostHealth? _health;

    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _checkedText = "";

    public bool HasHealth => Health is not null;
    public IReadOnlyList<HealthIssue> Issues => Health?.Issues ?? [];

    public string StatusText => Status switch
    {
        DashboardStatus.NotChecked => "Not checked",
        DashboardStatus.Checking => "Checking…",
        DashboardStatus.Ok => "Healthy",
        DashboardStatus.Info => "Healthy",
        DashboardStatus.Warning => "Needs attention",
        DashboardStatus.Critical => "Critical",
        DashboardStatus.Unreachable => "Unreachable",
        _ => "",
    };

    /// <summary>Sort key: worst first.</summary>
    public int Rank => Status switch
    {
        DashboardStatus.Critical => 0, DashboardStatus.Unreachable => 1, DashboardStatus.Warning => 2,
        DashboardStatus.Info => 3, DashboardStatus.Ok => 4, DashboardStatus.Checking => 5, _ => 6,
    };

    public double CpuPercent => Math.Min(100, Health?.LoadPercent ?? 0);
    public double MemoryPercent => Health?.MemUsedPercent ?? 0;
    public double DiskPercent => Health?.DiskMaxPercent ?? 0;

    public string CpuText => Health?.LoadPercent is { } p ? $"{p:0}%" + (Health.Load1 is { } l ? $"  (load {l:0.##})" : "") : "—";
    public string MemoryText => Health?.MemUsedPercent is { } p ? $"{p:0}% of {SystemInfo.FormatKb(Health.MemTotalKb!.Value)}" : "—";
    public string DiskText => Health?.DiskMaxPercent is { } p ? $"{p}%  {Health.DiskMaxMount}" : "—";
    public string UptimeText => Health?.Uptime is { } u ? (u.TotalDays >= 1 ? $"{(int)u.TotalDays} d {u.Hours} h" : $"{u.Hours} h {u.Minutes} min") : "—";
    public string UpdatesText => Health?.Updates switch
    {
        null => "—",
        { Manager: "windows" } w => w.RebootRequired ? "Reboot pending" : "—",
        { Updates.Count: 0, Problem: not null } => "Unknown",
        { Updates.Count: 0 } u => u.RebootRequired ? "Up to date · reboot" : "Up to date",
        { } u => $"{u.Updates.Count}" + (u.SecurityCount > 0 ? $" ({u.SecurityCount} security)" : "") + (u.RebootRequired ? " · reboot" : ""),
    };
}

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly HostsViewModel _hosts;
    private readonly Action<HostItemViewModel> _open;
    private CancellationTokenSource? _cts;

    public DashboardViewModel(HostsViewModel hosts, Action<HostItemViewModel> open)
    {
        _hosts = hosts;
        _open = open;
        View = CollectionViewSource.GetDefaultView(Rows);
        View.SortDescriptions.Add(new SortDescription(nameof(DashboardRow.Rank), ListSortDirection.Ascending));
        View.SortDescriptions.Add(new SortDescription(nameof(DashboardRow.Alias), ListSortDirection.Ascending));
        if (View is ICollectionViewLiveShaping live && live.CanChangeLiveSorting)
        {
            live.LiveSortingProperties.Add(nameof(DashboardRow.Rank));
            live.IsLiveSorting = true;
        }
    }

    public ObservableCollection<DashboardRow> Rows { get; } = new();
    public ICollectionView View { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAllCommand), nameof(CancelCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private int _progress;
    [ObservableProperty] private int _total;

    /// <summary>Show and check only ★ favourites (remembered in state.json).</summary>
    public bool FavoritesOnly
    {
        get => _hosts.State.Settings.DashboardFavoritesOnly;
        set
        {
            if (value == FavoritesOnly) return;
            _hosts.State.Settings.DashboardFavoritesOnly = value;
            _hosts.SaveState();
            OnPropertyChanged();
            Sync();
        }
    }

    /// <summary>Favourites only is on but nothing is starred yet.</summary>
    public bool NoFavorites => FavoritesOnly && Rows.Count == 0;

    /// <summary>Keeps one row per shown host (all connectable hosts, or only favourites), preserving earlier results.</summary>
    public void Sync()
    {
        var hosts = _hosts.Hosts.Where(h => h.CanConnect && (!FavoritesOnly || h.IsFavorite)).ToList();
        foreach (var row in Rows.Where(r => !hosts.Contains(r.Host)).ToList()) Rows.Remove(row);
        foreach (var h in hosts.Where(h => Rows.All(r => r.Host != h))) Rows.Add(new DashboardRow(h));
        OnPropertyChanged(nameof(NoFavorites));
        UpdateSummary();
    }

    private bool CanCheck() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAllAsync() => CheckAsync(Rows.ToList());

    [RelayCommand]
    private Task CheckOneAsync(DashboardRow? row) => row is null || row.Status == DashboardStatus.Checking ? Task.CompletedTask : CheckAsync([row]);

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void Open(DashboardRow? row)
    {
        if (row is not null) _open(row.Host);
    }

    private async Task CheckAsync(IReadOnlyList<DashboardRow> rows)
    {
        if (rows.Count == 0) return;
        bool all = rows.Count > 1;
        if (all) { IsBusy = true; Progress = 0; Total = rows.Count; _cts = new CancellationTokenSource(); }
        var token = all ? _cts!.Token : CancellationToken.None;
        using var gate = new SemaphoreSlim(4);

        async Task CheckRow(DashboardRow row)
        {
            await gate.WaitAsync(CancellationToken.None);
            try
            {
                if (token.IsCancellationRequested) return;
                row.Status = DashboardStatus.Checking;
                row.Error = null;
                var run = await _hosts.RunRemoteAsync(row.Host, HealthProbe.LinuxScript, HealthProbe.WindowsScript, TimeSpan.FromSeconds(40));
                if (!run.Ok)
                {
                    row.Health = null;
                    row.Error = run.Error;
                    row.Status = DashboardStatus.Unreachable;
                }
                else
                {
                    var health = HealthProbe.Parse(run.Output);
                    row.Health = health;
                    row.Status = health.Level switch
                    {
                        HealthLevel.Critical => DashboardStatus.Critical,
                        HealthLevel.Warning => DashboardStatus.Warning,
                        HealthLevel.Info => DashboardStatus.Info,
                        _ => DashboardStatus.Ok,
                    };
                }
                row.CheckedText = $"Checked {DateTime.Now:HH:mm}";
            }
            finally
            {
                gate.Release();
                if (all) Progress++;
                UpdateSummary();
            }
        }

        try
        {
            await Task.WhenAll(rows.Select(CheckRow));
        }
        finally
        {
            foreach (var r in rows.Where(r => r.Status == DashboardStatus.Checking)) r.Status = DashboardStatus.NotChecked;
            if (all) IsBusy = false;
            View.Refresh();
            UpdateSummary();
        }
    }

    private void UpdateSummary()
    {
        int checkedCount = Rows.Count(r => r.Status is not (DashboardStatus.NotChecked or DashboardStatus.Checking));
        var count = FavoritesOnly ? $"{Rows.Count} favourite{(Rows.Count == 1 ? "" : "s")}" : $"{Rows.Count} hosts";
        if (checkedCount == 0) { Summary = count; return; }
        var parts = new List<string> { count };
        void Add(DashboardStatus s, string label) { int n = Rows.Count(r => r.Status == s); if (n > 0) parts.Add($"{n} {label}"); }
        int healthy = Rows.Count(r => r.Status is DashboardStatus.Ok or DashboardStatus.Info);
        if (healthy > 0) parts.Add($"{healthy} healthy");
        Add(DashboardStatus.Warning, "need attention");
        Add(DashboardStatus.Critical, "critical");
        Add(DashboardStatus.Unreachable, "unreachable");
        Summary = string.Join(" · ", parts);
    }
}
