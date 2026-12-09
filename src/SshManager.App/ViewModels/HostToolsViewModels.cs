using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.Core.Remote;
using Wpf.Ui.Controls;

namespace SshManager.App.ViewModels;

// ======================= Ports =======================

public sealed partial class PortRow : ObservableObject
{
    public PortRow(ListeningPort? listening, int port, string protocol)
    {
        Listening = listening;
        Port = port;
        Protocol = protocol;
    }

    public ListeningPort? Listening { get; }
    public int Port { get; }
    public string Protocol { get; }
    public string ProtocolText => Protocol.ToUpperInvariant();
    public string Service => KnownPorts.Name(Port, Protocol) is { Length: > 0 } s ? s : "—";
    public string Process => Listening?.Process is { Length: > 0 } p ? p : Listening is null ? "" : "(hidden)";
    public string Addresses => Listening is null ? "not listed by the server" : string.Join(", ", Listening.Addresses.Select(a => a.Length == 0 ? "*" : a));
    public bool IsListed => Listening is not null;
    public Exposure? Exposure => Listening?.Exposure;
    public string ExposureText => Exposure switch
    {
        Core.Remote.Exposure.LocalOnly => "This server only",
        Core.Remote.Exposure.AllInterfaces => "All networks",
        Core.Remote.Exposure.SpecificAddress => "Specific address",
        _ => "—",
    };

    /// <summary>Risky service that is not limited to localhost (and, if tested, reachable).</summary>
    public string? Risk => Listening?.Risk is { } r && Reachable != false ? r : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReachableText), nameof(Risk), nameof(IsOpenFromHere), nameof(CanOpenRdp))]
    private bool? _reachable;

    public bool IsOpenFromHere => Reachable == true;

    /// <summary>Remote Desktop: the standard port, or a custom port owned by the Remote Desktop service.</summary>
    public bool IsRdp => Protocol == "tcp" && (Port == 3389 || Listening?.Process.Contains("TermService", StringComparison.OrdinalIgnoreCase) == true);
    public bool CanOpenRdp => IsRdp && Reachable == true;
    public string ReachableText => Reachable switch
    {
        true => "Open",
        false when Listening?.Exposure is Core.Remote.Exposure.AllInterfaces or Core.Remote.Exposure.SpecificAddress => "Blocked (firewall)",
        false => "Closed",
        _ => "",
    };
}

public sealed partial class PortsViewModel(HostItemViewModel host, HostsViewModel owner) : ObservableObject
{
    public ObservableCollection<PortRow> Rows { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _hasResults;

    [RelayCommand]
    private async Task CheckListeningAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = null;
        try
        {
            var run = await owner.RunRemoteAsync(host, PortsProbe.LinuxScript, PortsProbe.WindowsScript, TimeSpan.FromSeconds(40));
            if (!run.Ok) { Error = run.Error; return; }

            var ports = PortsProbe.Parse(run.Output);
            var tested = Rows.Where(r => r.Reachable is not null).ToDictionary(r => (r.Protocol, r.Port), r => r.Reachable);
            Rows.Clear();
            foreach (var p in ports)
                Rows.Add(new PortRow(p, p.Port, p.Protocol) { Reachable = tested.GetValueOrDefault((p.Protocol, p.Port)) });
            Note = ports.Count == 0
                ? "The server listed no listening ports — shared hosting usually hides them. Use Test from this PC to see what is reachable."
                : ports.All(p => p.Process.Length == 0) ? "Process names are hidden (they need root). Ports and addresses are still accurate." : null;
            UpdateSummary();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TestFromHereAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = null;
        try
        {
            var (target, viaProxy) = await owner.ResolveTargetAsync(host);
            if (string.IsNullOrEmpty(target)) { Error = "Could not work out the server address (ssh -G failed)."; return; }

            var candidates = Rows.Where(r => r.Protocol == "tcp" && r.Exposure != Core.Remote.Exposure.LocalOnly).Select(r => r.Port)
                .Concat(KnownPorts.CommonTcp).Distinct().ToList();
            _testedTarget = target;
            var results = await PortsProbe.ReachableFromHereAsync(target, candidates);

            foreach (var (port, open) in results)
            {
                var row = Rows.FirstOrDefault(r => r.Protocol == "tcp" && r.Port == port);
                if (row is not null) row.Reachable = open;
                else if (open) InsertSorted(new PortRow(null, port, "tcp") { Reachable = true });
            }
            Note = (viaProxy ? $"This host uses a jump host; tested {target} directly from this PC. " : $"Tested {target} from this PC. ")
                   + $"{results.Count(r => r.Value)} of {results.Count} ports answered.";
            UpdateSummary();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string? _testedTarget;

    /// <summary>Opens Windows Remote Desktop (mstsc) to the address that was tested; sign-in happens in mstsc.</summary>
    [RelayCommand]
    private void OpenRdp(PortRow? row)
    {
        if (row is not { CanOpenRdp: true } || string.IsNullOrEmpty(_testedTarget)) return;
        var host = _testedTarget.Contains(':') && !_testedTarget.StartsWith('[') ? $"[{_testedTarget}]" : _testedTarget;
        var address = row.Port == 3389 ? host : $"{host}:{row.Port}";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mstsc.exe") { ArgumentList = { "/v:" + address }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Error = "Could not start Remote Desktop (mstsc): " + ex.Message;
        }
    }

    private void InsertSorted(PortRow row)
    {
        int i = 0;
        while (i < Rows.Count && (Rows[i].Protocol != row.Protocol ? string.CompareOrdinal(Rows[i].Protocol, row.Protocol) < 0 : Rows[i].Port < row.Port)) i++;
        Rows.Insert(i, row);
    }

    private void UpdateSummary()
    {
        HasResults = Rows.Count > 0;
        int listening = Rows.Count(r => r.IsListed);
        int open = Rows.Count(r => r.Reachable == true);
        int risks = Rows.Count(r => r.Risk is not null);
        var parts = new List<string>();
        if (listening > 0) parts.Add($"{listening} listening");
        if (Rows.Any(r => r.Reachable is not null)) parts.Add($"{open} open from this PC");
        parts.Add(risks == 0 ? "no warnings" : $"{risks} warning{(risks == 1 ? "" : "s")}");
        Summary = string.Join(" · ", parts);
    }
}

// ======================= Logs =======================

public sealed partial class LogsViewModel : ObservableObject
{
    private readonly HostItemViewModel _host;
    private readonly HostsViewModel _owner;
    private IReadOnlyList<LogEntry> _entries = [];

    public LogsViewModel(HostItemViewModel host, HostsViewModel owner)
    {
        _host = host;
        _owner = owner;
    }

    public ObservableCollection<LogFile> Files { get; } = new();
    public ObservableCollection<LogGroup> Groups { get; } = new();
    public IReadOnlyList<int> LineCounts { get; } = [200, 500, 1000, 5000];

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _searchedOnce;
    [ObservableProperty] private LogFile? _selectedFile;
    [ObservableProperty] private int _lineCount = 500;
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _loadedText = "";
    [ObservableProperty] private string _counts = "";
    [ObservableProperty] private bool _showErrors = true;
    [ObservableProperty] private bool _showWarnings = true;
    [ObservableProperty] private bool _showNotices = true;
    [ObservableProperty] private bool _showOther = true;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _groupedView;
    [ObservableProperty] private LogGroup? _groupFilter;

    public bool HasFile => SelectedFile is not null;

    [RelayCommand]
    private async Task FindLogsAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = null;
        LogFile? select = null;
        try
        {
            var run = await _owner.RunRemoteAsync(_host, LogProbe.DiscoverLinux, LogProbe.DiscoverWindows, TimeSpan.FromSeconds(90));
            if (!run.Ok) { Error = run.Error; return; }
            var previous = SelectedFile?.Path;
            Files.Clear();
            foreach (var f in LogProbe.ParseDiscovery(run.Output)) Files.Add(f);
            SearchedOnce = true;
            if (Files.Count == 0) Error = "No error logs found in your home folder or the usual system locations.";
            select = Files.FirstOrDefault(f => f.Path == previous) ?? Files.FirstOrDefault(f => f.Readable);
        }
        finally
        {
            IsBusy = false;
        }
        // Selecting loads the file, so do it once discovery is no longer "busy".
        if (select is not null) SelectedFile = select;
    }

    partial void OnSelectedFileChanged(LogFile? value)
    {
        OnPropertyChanged(nameof(HasFile));
        GroupFilter = null;
        if (value is not null) _ = LoadAsync();
    }

    partial void OnLineCountChanged(int value)
    {
        if (SelectedFile is not null) _ = LoadAsync();
    }

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        var file = SelectedFile;
        if (file is null || IsBusy) return;
        if (!file.Readable)
        {
            _entries = [];
            ApplyFilter();
            Error = $"No permission to read {file.Path}.";
            return;
        }

        IsBusy = true;
        Error = null;
        try
        {
            var run = await _owner.RunRemoteAsync(_host, LogProbe.ReadLinux(file.Path, LineCount), LogProbe.ReadWindows(file.Path, LineCount), TimeSpan.FromSeconds(60));
            if (file != SelectedFile) return; // user picked another file meanwhile
            if (!run.Ok) { Error = run.Error; return; }
            _entries = LogAnalyzer.Parse(run.Output.Replace("\r\n", "\n").TrimEnd('\n'));
            LoadedText = $"Last {LineCount:N0} lines · loaded {DateTime.Now:t}";
            ApplyFilter();
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnShowErrorsChanged(bool value) => ApplyFilter();
    partial void OnShowWarningsChanged(bool value) => ApplyFilter();
    partial void OnShowNoticesChanged(bool value) => ApplyFilter();
    partial void OnShowOtherChanged(bool value) => ApplyFilter();
    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnGroupFilterChanged(LogGroup? value) => ApplyFilter();

    [RelayCommand]
    private void ShowGroup(LogGroup? group)
    {
        if (group is null) return;
        GroupFilter = group;
        GroupedView = false;
    }

    [RelayCommand]
    private void ClearGroupFilter() => GroupFilter = null;

    private bool LevelVisible(LogLevel level) => level switch
    {
        LogLevel.Error => ShowErrors,
        LogLevel.Warning => ShowWarnings,
        LogLevel.Notice => ShowNotices,
        _ => ShowOther,
    };

    private void ApplyFilter()
    {
        var search = Search.Trim();
        var visible = _entries.Where(e => LevelVisible(e.Level)
                                          && (search.Length == 0 || e.Text.Contains(search, StringComparison.OrdinalIgnoreCase)))
                              .ToList();

        Groups.Clear();
        foreach (var g in LogAnalyzer.Group(visible)) Groups.Add(g);

        var shown = GroupFilter is null ? visible : visible.Where(e => e.Key == GroupFilter.Key).ToList();
        Text = string.Join("\n", shown.Select(e => e.Text));

        int errors = _entries.Count(e => e.Level == LogLevel.Error);
        int warnings = _entries.Count(e => e.Level == LogLevel.Warning);
        int notices = _entries.Count(e => e.Level == LogLevel.Notice);
        Counts = _entries.Count == 0 ? "" :
            $"{errors:N0} errors · {warnings:N0} warnings · {notices:N0} notices · {Groups.Count:N0} distinct messages";
    }
}

// ======================= Software =======================

public sealed record SoftwareCategoryGroup(string Name, SymbolRegular Icon, IReadOnlyList<SoftwareItem> Items)
{
    public bool IsFrameworks => Name == SoftwareCategories.Framework;
    public string Header => $"{Name} ({Items.Count})";
}

public sealed partial class SoftwareViewModel(HostItemViewModel host, HostsViewModel owner) : ObservableObject
{
    private IReadOnlyList<string> _allPackages = [];

    public ObservableCollection<SoftwareCategoryGroup> Categories { get; } = new();
    public ObservableCollection<string> PhpExtensions { get; } = new();
    public ObservableCollection<string> Packages { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _fetchedText = "";
    [ObservableProperty] private bool _hasResults;
    [ObservableProperty] private string _packageSearch = "";
    [ObservableProperty] private string _packagesHeader = "";

    [RelayCommand]
    private async Task DetectAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = null;
        try
        {
            var run = await owner.RunRemoteAsync(host, SoftwareProbe.LinuxScript, SoftwareProbe.WindowsScript, TimeSpan.FromSeconds(120));
            if (!run.Ok) { Error = run.Error; return; }
            var report = SoftwareProbe.Parse(run.Output, DateTime.Today);

            Categories.Clear();
            foreach (var name in SoftwareCategories.Order)
            {
                var items = report.Items.Where(i => i.Category == name).ToList();
                if (items.Count > 0) Categories.Add(new SoftwareCategoryGroup(name, IconFor(name), items));
            }

            PhpExtensions.Clear();
            foreach (var e in report.PhpExtensions) PhpExtensions.Add(e);

            _allPackages = report.Packages;
            PackagesHeader = report.Packages.Count == 0 ? "" :
                $"All {(report.PackageSource == "Installed programs" ? "installed programs" : report.PackageSource + " packages")} ({report.Packages.Count:N0})";
            FilterPackages();

            int eol = report.Items.Count(i => i.Eol?.Status == EolStatus.EndOfLife);
            int soon = report.Items.Count(i => i.Eol?.Status == EolStatus.EndingSoon);
            Summary = $"{report.Items.Count} detected" + (eol > 0 ? $" · {eol} past end of life" : "") + (soon > 0 ? $" · {soon} ending soon" : "");
            FetchedText = $"Updated {DateTime.Now:t}";
            HasResults = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnPackageSearchChanged(string value) => FilterPackages();

    private void FilterPackages()
    {
        Packages.Clear();
        var q = PackageSearch.Trim();
        foreach (var p in _allPackages.Where(p => q.Length == 0 || p.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(3000))
            Packages.Add(p);
    }

    private static SymbolRegular IconFor(string category) => category switch
    {
        SoftwareCategories.WebServer => SymbolRegular.Globe24,
        SoftwareCategories.Runtime => SymbolRegular.Code24,
        SoftwareCategories.Database => SymbolRegular.Database24,
        SoftwareCategories.Framework => SymbolRegular.Apps24,
        SoftwareCategories.PackageManager => SymbolRegular.Box24,
        SoftwareCategories.Tools => SymbolRegular.Wrench24,
        _ => SymbolRegular.Window24,
    };
}
