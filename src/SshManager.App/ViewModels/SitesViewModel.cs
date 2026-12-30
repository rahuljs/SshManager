using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Dialogs;
using SshManager.Core.Remote;
using SshManager.Core.State;

namespace SshManager.App.ViewModels;

/// <summary>One hosted site on one server (from a scan, or from a host's own site list).</summary>
public sealed class HostedSiteRow(HostItemViewModel host, SiteEntry site, bool inHostList)
{
    public HostItemViewModel Host { get; } = host;
    public SiteEntry Site { get; } = site;
    public bool InHostList { get; } = inHostList;

    /// <summary>What screen readers say for this row.</summary>
    public override string ToString() => $"{Name}, {Folder}";

    public string Server => Host.Alias;
    public string Name => Site.Name;
    public string Folder => Site.Folder;
    public string Detail => string.Join("  ·  ", new[] { Site.KindsText, Site.Owner.Length > 0 ? "owner " + Site.Owner : "" }.Where(s => s.Length > 0));
    public string AliasesText => Site.AliasesText;
    public bool IsWebsite => RemoteFiles.LooksLikeDomain(Site.Name);

    public bool Matches(string q)
        => q.Length == 0 || Name.Contains(q, StringComparison.OrdinalIgnoreCase) || Folder.Contains(q, StringComparison.OrdinalIgnoreCase)
           || Server.Contains(q, StringComparison.OrdinalIgnoreCase) || Site.Aliases.Any(a => a.Contains(q, StringComparison.OrdinalIgnoreCase))
           || Site.Owner.Contains(q, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Sites page: every hosted site on every server in one list. Scan servers (read-only), then open a shell in a site's
/// folder, make it a saved connection, browse its files, open it in VS Code or the browser.
/// </summary>
public sealed partial class SitesViewModel : ObservableObject
{
    public const string AllServers = "All servers";

    private readonly HostsViewModel _hosts;

    public SitesViewModel(HostsViewModel hosts)
    {
        _hosts = hosts;
        RowsView = CollectionViewSource.GetDefaultView(Rows);
        RowsView.Filter = o => o is HostedSiteRow r && (Server == AllServers || r.Server.Equals(Server, StringComparison.OrdinalIgnoreCase)) && r.Matches(Search.Trim());
        RowsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HostedSiteRow.Server)));
        Browser = new FolderBrowserViewModel(hosts, this);
    }

    public ObservableCollection<HostedSiteRow> Rows { get; } = new();
    public ICollectionView RowsView { get; }
    public ObservableCollection<string> Servers { get; } = new();
    public FolderBrowserViewModel Browser { get; }

    [ObservableProperty] private string _server = AllServers;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private HostedSiteRow? _selectedRow;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ScanCommand))] private bool _isScanning;
    [ObservableProperty] private string _scanStatus = "";
    [ObservableProperty] private string? _error;

    public bool HasRows => Rows.Count > 0;
    public string Summary
    {
        get
        {
            int shown = RowsView.Cast<object>().Count();
            var servers = Rows.Select(r => r.Server).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            return Rows.Count == 0 ? "" : $"{shown} of {Rows.Count} site{(Rows.Count == 1 ? "" : "s")} on {servers} server{(servers == 1 ? "" : "s")}";
        }
    }

    partial void OnServerChanged(string value) { RowsView.Refresh(); OnPropertyChanged(nameof(Summary)); }
    partial void OnSearchChanged(string value) { RowsView.Refresh(); OnPropertyChanged(nameof(Summary)); }

    partial void OnSelectedRowChanged(HostedSiteRow? value)
    {
        if (value is not null) _ = Browser.OpenAsync(value.Host, value.Folder);
    }

    /// <summary>Hosts that are real servers. Terminal entries (own RemoteCommand) are skipped: they repeat another host.</summary>
    private IEnumerable<HostItemViewModel> ServerHosts
        => _hosts.Hosts.Where(h => h.CanConnect && !h.Block.IsMatch &&
                                   !(h.Block.Get("RemoteCommand") is { Length: > 0 } rc && !rc.Equals("none", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Rebuilds the list from saved scans and the hosts' own site lists (called when the page opens).</summary>
    public void Sync()
    {
        var keep = SelectedRow is { } sel ? (sel.Server, sel.Folder) : default;
        var hosts = ServerHosts.ToList();

        var current = Server;
        Servers.Clear();
        Servers.Add(AllServers);
        foreach (var h in hosts.OrderBy(h => h.Alias, StringComparer.OrdinalIgnoreCase)) Servers.Add(h.Alias);
        Server = Servers.Contains(current) ? current : AllServers;

        Rows.Clear();
        foreach (var h in hosts.OrderBy(h => h.Alias, StringComparer.OrdinalIgnoreCase))
        {
            var own = _hosts.State.Sites.TryGetValue(h.Alias, out var l) ? l : new List<SiteEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var scanned = _hosts.State.SiteScans.TryGetValue(h.Alias, out var scan) ? scan.Sites : new List<SiteEntry>();
            foreach (var s in scanned.Concat(own).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                if (seen.Add(s.Folder)) Rows.Add(new HostedSiteRow(h, s, own.Any(o => o.Folder == s.Folder)));
        }
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(Summary));
        if (keep != default)
            SelectedRow = Rows.FirstOrDefault(r => r.Server.Equals(keep.Server, StringComparison.OrdinalIgnoreCase) && r.Folder == keep.Folder);
    }

    // ---------- scan ----------

    private bool CanScan() => !IsScanning;

    /// <summary>Read-only vhost scan of the chosen server, or of every server (once per address + user).</summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        var all = ServerHosts.ToList();
        List<HostItemViewModel> targets;
        if (Server == AllServers)
        {
            // Hosts that log in to the same address as the same user see the same sites: scan one of them.
            targets = all.GroupBy(h => $"{(h.Block.Get("HostName") ?? h.Alias).ToLowerInvariant()}|{h.Block.Get("User")}|{h.Block.Get("Port") ?? "22"}")
                         .Select(g => g.OrderBy(h => h.Alias.Length).First()).ToList();
            if (targets.Count == 0) { _hosts.Toast.Warning("Add a host first."); return; }
            if (targets.Count > 1 && !_hosts.Dialogs.Confirm("Scan all servers",
                    $"Read the website list on {targets.Count} servers ({string.Join(", ", targets.Take(6).Select(t => t.Alias))}{(targets.Count > 6 ? ", …" : "")})?\n\n" +
                    "Read-only: it reads cPanel, nginx, Apache and IIS settings and the usual web folders. Servers that need a password you haven't saved are skipped.",
                    "Scan")) return;
        }
        else
        {
            var one = all.FirstOrDefault(h => h.Alias.Equals(Server, StringComparison.OrdinalIgnoreCase));
            if (one is null) return;
            targets = [one];
        }

        IsScanning = true;
        Error = null;
        var failures = new List<string>();
        int found = 0, done = 0;
        ScanStatus = $"Scanning {targets.Count} server{(targets.Count == 1 ? "" : "s")}…";
        using var gate = new SemaphoreSlim(3);
        try
        {
            await Task.WhenAll(targets.Select(async host =>
            {
                await gate.WaitAsync();
                try
                {
                    var run = await _hosts.RunRemoteAsync(host, SitesProbe.LinuxScript, SitesProbe.WindowsScript, TimeSpan.FromSeconds(45));
                    if (!run.Ok) { failures.Add($"{host.Alias}: {run.Error}"); return; }
                    var sites = SitesProbe.Parse(run.Output);
                    _hosts.State.SiteScans[host.Alias] = new SiteScan { When = DateTime.Now, Sites = sites };
                    found += sites.Count;
                }
                finally
                {
                    done++;
                    ScanStatus = $"Scanned {done} of {targets.Count}…";
                    gate.Release();
                }
            }));
        }
        finally
        {
            IsScanning = false;
        }
        _hosts.SaveState();
        Sync();
        ScanStatus = $"Found {found} site{(found == 1 ? "" : "s")} · {DateTime.Now:HH:mm}";
        if (failures.Count > 0) Error = "Couldn't scan " + string.Join("\n", failures);
    }

    // ---------- site actions ----------

    [RelayCommand]
    private Task ShellHereAsync(HostedSiteRow? row)
        => row is null ? Task.CompletedTask : _hosts.OpenShellInAsync(row.Host, row.Folder);

    [RelayCommand]
    private void NewConnection(HostedSiteRow? row)
    {
        if (row is null) return;
        if (_hosts.CopySiteAsConnection(row.Host, row.Site) is not null) Sync();
    }

    [RelayCommand]
    private void OpenWebsite(HostedSiteRow? row)
    {
        if (row is null || !row.IsWebsite) return;
        Process.Start(new ProcessStartInfo("https://" + row.Name + "/") { UseShellExecute = true });
    }

    [RelayCommand]
    private Task OpenInVsCodeAsync(HostedSiteRow? row)
        => row is null ? Task.CompletedTask : OpenVsCodeAsync(row.Host, row.Folder);

    [RelayCommand]
    private void CopyPath(HostedSiteRow? row)
    {
        if (row is null) return;
        Clipboard.SetText(row.Folder);
        _hosts.Toast.Success("Path copied.");
    }

    /// <summary>Puts the site in the host's own list (Commands tab, Start folder choices).</summary>
    [RelayCommand]
    private void AddToHost(HostedSiteRow? row)
    {
        if (row is null || row.InHostList) return;
        var s = row.Site;
        _hosts.State.SitesFor(row.Server).Add(new SiteEntry { Name = s.Name, Folder = s.Folder, Kinds = s.Kinds.ToList(), Source = s.Source, Owner = s.Owner, Aliases = s.Aliases.ToList() });
        _hosts.SaveState();
        row.Host.RefreshStartFolder();
        _hosts.Toast.Success($"Added {s.Name} to {row.Server}'s Commands tab.");
        Sync();
    }

    [RelayCommand]
    private void UseAsStartFolder(HostedSiteRow? row)
    {
        if (row is null) return;
        row.Host.StartFolder = row.Folder;
        row.Host.RefreshStartFolder();
        _hosts.Toast.Success($"Connect now opens {row.Server} in {row.Folder}.");
    }

    // ---------- shared with the folder browser ----------

    internal async Task OpenVsCodeAsync(HostItemViewModel host, string folder)
    {
        var code = VsCode.Find();
        if (code is null)
        {
            _hosts.Dialogs.Info("VS Code not found", "Install Visual Studio Code and its Remote - SSH extension, then try again.");
            return;
        }
        if (_hosts.Session.SshFlagPath is not null)
        {
            _hosts.Dialogs.Info("Different ssh config", "SSH Manager is editing a config other than ~/.ssh/config. VS Code reads ~/.ssh/config, so it won't know this host.");
            return;
        }
        if (!await _hosts.EnsureSavedAsync(host, "open it in VS Code")) return;
        try
        {
            VsCode.OpenRemoteFolder(code, host.Alias, folder);
            _hosts.Toast.Show("Opening in VS Code (needs the Remote - SSH extension)…");
        }
        catch (Exception ex)
        {
            _hosts.Toast.Error(ex.Message);
        }
    }

    internal void NewConnectionForFolder(HostItemViewModel host, string folder)
    {
        var known = Rows.FirstOrDefault(r => r.Host == host && r.Folder == folder)?.Site;
        var site = known ?? new SiteEntry { Name = SitesProbe.NameFromFolder(folder), Folder = folder, Source = "manual" };
        if (_hosts.CopySiteAsConnection(host, site) is not null) Sync();
    }
}

/// <summary>Read-only remote folder browser: list, go up, open subfolders, peek at files.</summary>
public sealed partial class FolderBrowserViewModel : ObservableObject
{
    private readonly HostsViewModel _hosts;
    private readonly SitesViewModel _sites;
    private int _request;

    public FolderBrowserViewModel(HostsViewModel hosts, SitesViewModel sites)
    {
        _hosts = hosts;
        _sites = sites;
    }

    public ObservableCollection<RemoteFileEntry> Entries { get; } = new();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFolder), nameof(Title))] private HostItemViewModel? _host;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Title))] private string _path = "";
    [ObservableProperty] private string _pathText = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private RemoteFileEntry? _selectedEntry;

    public bool HasFolder => Host is not null;
    public string Title => Host is null ? "" : $"{Host.Alias}  ·  {Path}";

    public async Task OpenAsync(HostItemViewModel host, string folder)
    {
        int id = ++_request;
        Host = host;
        PathText = folder;
        IsLoading = true;
        Error = null;
        try
        {
            var run = await _hosts.RunRemoteAsync(host, RemoteFiles.ListLinux(folder), RemoteFiles.ListWindows(folder), TimeSpan.FromSeconds(30));
            if (id != _request) return; // a newer click won
            if (!run.Ok) { Error = run.Error; return; }
            var listing = RemoteFiles.ParseListing(run.Output, folder);
            if (listing.Missing) { Error = $"{folder} doesn't exist on {host.Alias}, or this login can't open it."; return; }
            Path = listing.Path;
            PathText = listing.Path;
            Entries.Clear();
            foreach (var e in listing.Entries) Entries.Add(e);
            int folders = listing.Entries.Count(e => e.IsFolder);
            Status = $"{folders} folder{(folders == 1 ? "" : "s")}, {listing.Entries.Count - folders} file{(listing.Entries.Count - folders == 1 ? "" : "s")}" +
                     (listing.Truncated ? $" (first {RemoteFiles.MaxEntries} shown)" : "");
        }
        finally
        {
            if (id == _request) IsLoading = false;
        }
    }

    [RelayCommand]
    private Task Go() => Host is null || PathText.Trim().Length == 0 ? Task.CompletedTask : OpenAsync(Host, PathText.Trim());

    [RelayCommand]
    private Task Refresh() => Host is null ? Task.CompletedTask : OpenAsync(Host, Path.Length > 0 ? Path : PathText);

    [RelayCommand]
    private Task Up()
        => Host is null || RemoteFiles.Parent(Path) is not { } parent ? Task.CompletedTask : OpenAsync(Host, parent);

    /// <summary>Folder: go in. File: read-only preview of its start.</summary>
    [RelayCommand]
    private async Task OpenEntryAsync(RemoteFileEntry? entry)
    {
        if (Host is null || entry is null) return;
        var full = RemoteFiles.Combine(Path, entry.Name);
        if (entry.IsFolder) { await OpenAsync(Host, full); return; }

        var host = Host;
        IsLoading = true;
        RemoteRun run;
        try { run = await _hosts.RunRemoteAsync(host, RemoteFiles.PreviewLinux(full), RemoteFiles.PreviewWindows(full), TimeSpan.FromSeconds(30)); }
        finally { IsLoading = false; }
        if (!run.Ok) { _hosts.Toast.Error(run.Error ?? "Couldn't read the file."); return; }
        var preview = RemoteFiles.ParsePreview(run.Output);
        if (preview.Missing) { _hosts.Toast.Warning("That file is gone, or this login can't read it."); return; }
        if (preview.Binary) { _hosts.Dialogs.Info(entry.Name, $"{full}\n\n{RemoteFiles.FormatSize(preview.Size)} · binary file (no preview)."); return; }

        var note = $"{full}  ·  {RemoteFiles.FormatSize(preview.Size)}" + (preview.Truncated ? $"  ·  first {RemoteFiles.FormatSize(RemoteFiles.PreviewBytes)} shown" : "") + "  ·  read-only";
        if (_hosts.Dialogs.ShowForm(entry.Name, new FilePreviewView { DataContext = new FilePreviewModel(note, preview.Text) }, "Copy text"))
        {
            Clipboard.SetText(preview.Text);
            _hosts.Toast.Success("Copied.");
        }
    }

    [RelayCommand]
    private Task ShellHere() => Host is null ? Task.CompletedTask : _hosts.OpenShellInAsync(Host, Path);

    [RelayCommand]
    private void NewConnectionHere()
    {
        if (Host is not null && Path.Length > 0) _sites.NewConnectionForFolder(Host, Path);
    }

    [RelayCommand]
    private Task VsCodeHere() => Host is null ? Task.CompletedTask : _sites.OpenVsCodeAsync(Host, Path);

    [RelayCommand]
    private void CopyPath()
    {
        var text = SelectedEntry is { } e ? RemoteFiles.Combine(Path, e.Name) : Path;
        if (text.Length == 0) return;
        Clipboard.SetText(text);
        _hosts.Toast.Success("Path copied.");
    }
}

public sealed record FilePreviewModel(string Note, string Text);

/// <summary>Finds VS Code and opens a folder on a server through its Remote - SSH extension.</summary>
internal static class VsCode
{
    public static string? Find()
    {
        if (!OperatingSystem.IsWindows()) return SshManager.Core.Tools.Platform.FindOnPath("code") ?? (File.Exists("/snap/bin/code") ? "/snap/bin/code" : null);
        var candidates = new List<string>
        {
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "bin", "code.cmd"),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "bin", "code.cmd"),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(System.IO.Path.Combine(dir.Trim(), "code.cmd"));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>vscode-remote://ssh-remote+ALIAS/abs/path (Windows servers: /C:/path).</summary>
    public static string FolderUri(string alias, string folder)
    {
        var path = folder.Replace('\\', '/');
        if (!path.StartsWith('/')) path = "/" + path;
        var encoded = string.Join('/', path.Split('/').Select(Uri.EscapeDataString)).Replace("%3A", ":");
        return $"vscode-remote://ssh-remote+{alias}{encoded}";
    }

    public static void OpenRemoteFolder(string codeCmd, string alias, string folder)
    {
        var psi = new ProcessStartInfo(codeCmd) { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("--folder-uri");
        psi.ArgumentList.Add(FolderUri(alias, folder));
        Process.Start(psi);
    }
}
