using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Dialogs;
using SshManager.Core.Remote;

namespace SshManager.App.ViewModels;

/// <summary>One row in the Sites list. The first row is always the login's home folder.</summary>
public sealed class SiteItem(SiteEntry entry, bool isHome = false)
{
    public SiteEntry Entry { get; } = entry;
    public bool IsHome { get; } = isHome;
    public string Name => IsHome ? "Home folder" : Entry.Name;
    public string Folder => IsHome ? "~" : Entry.Folder;
    public string Detail => IsHome ? "where ssh logs in" : Entry.KindsText;
}

/// <summary>
/// Commands tab: pick a site (folder), type or pick a command, run it with live output here
/// (non-interactive) or in a terminal (interactive). Sites and saved commands live in state.json.
/// </summary>
public sealed partial class CommandsViewModel : ObservableObject
{
    private const int MaxOutputChars = 400_000;

    private readonly HostItemViewModel _host;
    private readonly HostsViewModel _owner;
    private CancellationTokenSource? _cts;
    private readonly StringBuilder _buffer = new();
    private readonly DispatcherTimer _flush;
    private bool _truncated;

    public CommandsViewModel(HostItemViewModel host, HostsViewModel owner)
    {
        _host = host;
        _owner = owner;
        _flush = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => FlushOutput(), Application.Current.Dispatcher);
        LoadSites();
        SelectedSite = Sites.FirstOrDefault();
    }

    public ObservableCollection<SiteItem> Sites { get; } = new();
    public ObservableCollection<SavedCommand> Saved { get; } = new();
    public ObservableCollection<CommandSuggestion> Suggestions { get; } = new();

    [ObservableProperty] private SiteItem? _selectedSite;
    [ObservableProperty] private string _folder = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(RunInTerminalCommand), nameof(SaveCommand))] private string _commandText = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(StopCommand))] private bool _isRunning;
    [ObservableProperty] private bool _isFinding;
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _failed;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _hint;

    private bool IsWindows => _host.DeviceType == DeviceType.Windows;
    private string FolderOrHome => Folder.Trim() is "" or "~" ? "" : Folder.Trim();

    partial void OnSelectedSiteChanged(SiteItem? value)
    {
        if (value is null) return;
        Folder = value.IsHome ? "" : value.Entry.Folder;
        RefreshSavedAndSuggestions();
    }

    private void LoadSites()
    {
        var selected = SelectedSite?.Folder;
        Sites.Clear();
        Sites.Add(new SiteItem(new SiteEntry { Name = "Home folder" }, isHome: true));
        foreach (var s in _owner.State.SitesFor(_host.Alias).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            Sites.Add(new SiteItem(s));
        SelectedSite = Sites.FirstOrDefault(s => s.Folder == selected) ?? Sites[0];
    }

    private void RefreshSavedAndSuggestions()
    {
        // Commands saved for this folder first, then ones saved for the home folder (they run wherever they were saved).
        var folder = FolderOrHome;
        Saved.Clear();
        foreach (var c in _owner.State.CommandsFor(_host.Alias)
                     .OrderBy(c => c.Folder == folder ? 0 : 1).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                     .Where(c => c.Folder == folder || c.Folder.Length == 0))
            Saved.Add(c);

        Suggestions.Clear();
        var kinds = SelectedSite is { IsHome: false } s ? s.Entry.Kinds : new List<string>();
        foreach (var t in CommandTemplates.For(kinds, IsWindows)) Suggestions.Add(t);
    }

    // ---------- sites ----------

    /// <summary>
    /// Scans the server's vhosts (read-only) and shows them for review: tick Add path and/or New connection.
    /// </summary>
    [RelayCommand]
    private async Task FindSitesAsync()
    {
        if (IsFinding) return;
        IsFinding = true;
        Error = null;
        List<SiteEntry> found;
        try
        {
            var run = await _owner.RunRemoteAsync(_host, SitesProbe.LinuxScript, SitesProbe.WindowsScript, TimeSpan.FromSeconds(45));
            if (!run.Ok) { Error = run.Error; return; }
            found = SitesProbe.Parse(run.Output);
        }
        finally
        {
            IsFinding = false;
        }

        var list = _owner.State.SitesFor(_host.Alias);
        // Refresh what we know about sites already in the list (types, owner, extra domains).
        foreach (var site in found)
            if (list.FirstOrDefault(s => s.Folder == site.Folder) is { } existing)
            {
                existing.Kinds = site.Kinds; existing.Owner = site.Owner; existing.Aliases = site.Aliases;
                if (existing.Source != "manual" && site.Source != "dir") existing.Name = site.Name;
            }
        _owner.SaveState();
        LoadSites();

        if (found.Count == 0)
        {
            _owner.Toast.Warning("No websites found in the usual places. Use Add folder to add one by hand.");
            return;
        }

        var user = _host.Block.Get("User") ?? "";
        var model = new VhostScanModel(_host.Alias, user, found.Select(s => new VhostRow(s, list.Any(x => x.Folder == s.Folder))));
        if (!_owner.Dialogs.ShowForm($"Vhosts on {_host.Alias}", new VhostScanView { DataContext = model }, "Apply")) return;

        int added = 0;
        foreach (var row in model.Rows.Where(r => r.AddPath && !r.AlreadyAdded)) { list.Add(row.Site); added++; }
        _owner.SaveState();
        LoadSites();

        var newHosts = model.Rows.Where(r => r.NewConnection).Select(r => r.Site).ToList();
        IReadOnlyList<string> created = newHosts.Count == 0 ? Array.Empty<string>() : _owner.CreateConnectionsFromSites(_host, newHosts, model.LoginAsOwner);

        var parts = new List<string>();
        if (added > 0) parts.Add($"added {added} path{(added == 1 ? "" : "s")}");
        if (created.Count > 0) parts.Add($"created {created.Count} connection{(created.Count == 1 ? "" : "s")} ({string.Join(", ", created.Take(3))}{(created.Count > 3 ? ", …" : "")}) — press Save to write them to the ssh config");
        if (parts.Count > 0) _owner.Toast.Show(char.ToUpper(parts[0][0]) + string.Join("; ", parts)[1..] + ".", Services.ToastKind.Success, seconds: 12);
    }

    // ---------- per-site actions (right-click) ----------

    [RelayCommand]
    private void CopyAsConnection(SiteItem? item)
    {
        if (item is null || item.IsHome) return;
        var site = item.Entry;
        var user = _host.Block.Get("User") ?? "";
        bool ownerOption = site.Owner.Length > 0 && site.Owner != "root" && !site.Owner.Equals(user, StringComparison.Ordinal);
        var alias = SitesProbe.AliasFor(site.Name);
        var message = $"Create a new connection \"{alias}\" that logs in like {_host.Alias}" + (user.Length > 0 ? $" (as {user})" : "") +
                      $" and opens in\n{site.Folder}." +
                      (ownerOption ? $"\n\nOr log in as the folder's owner, {site.Owner}. That user needs its own key or password (use Set up key login on the new host)." : "") +
                      "\n\nNothing is saved until you press Save.";
        bool asOwner;
        if (ownerOption)
        {
            var choice = _owner.Dialogs.Ask("Copy as new connection", message, $"Create (as {(user.Length > 0 ? user : "same user")})", $"Create as {site.Owner}");
            if (choice == DialogChoice.Primary) asOwner = false;
            else if (choice == DialogChoice.Secondary) asOwner = true;
            else return;
        }
        else
        {
            if (!_owner.Dialogs.Confirm("Copy as new connection", message, "Create")) return;
            asOwner = false;
        }
        var created = _owner.CreateConnectionsFromSites(_host, [site], asOwner);
        if (created.Count > 0) _owner.Toast.Success($"Created {created[0]}. Press Save to write it to the ssh config.");
    }

    [RelayCommand]
    private void UseSiteAsStartFolder(SiteItem? item)
    {
        if (item is null) return;
        SelectedSite = item;
        UseAsStartFolder();
    }

    [RelayCommand]
    private void AddSite()
    {
        var model = new SiteModel { Folder = FolderOrHome };
        if (!_owner.Dialogs.ShowForm("Add site or folder", new SiteView { DataContext = model }, "Add", model.Validate)) return;
        var folder = model.Folder.Trim().TrimEnd('/');
        var list = _owner.State.SitesFor(_host.Alias);
        if (list.Any(s => s.Folder == folder)) { _owner.Toast.Warning("That folder is already in the list."); return; }
        list.Add(new SiteEntry
        {
            Name = model.Name.Trim().Length > 0 ? model.Name.Trim() : SitesProbe.NameFromFolder(folder),
            Folder = folder,
            Source = "manual",
        });
        _owner.SaveState();
        LoadSites();
        SelectedSite = Sites.FirstOrDefault(s => s.Folder == folder);
    }

    [RelayCommand]
    private void RemoveSite(SiteItem? item)
    {
        if (item is null || item.IsHome) return;
        if (!_owner.Dialogs.Confirm("Remove site", $"Remove {item.Name} ({item.Folder}) from this list?\n\nNothing is changed on the server. Commands saved for this folder are kept.", "Remove")) return;
        _owner.State.SitesFor(_host.Alias).Remove(item.Entry);
        _owner.SaveState();
        LoadSites();
    }

    /// <summary>Makes Connect (and the host list's Enter / double-click) open in this folder.</summary>
    [RelayCommand]
    private void UseAsStartFolder()
    {
        var folder = FolderOrHome;
        _host.StartFolder = folder;
        _host.RefreshStartFolder();
        _owner.Toast.Success(folder.Length == 0
            ? $"Connect opens {_host.Alias} in the home folder again."
            : $"Connect now opens {_host.Alias} in {folder}.");
    }

    [RelayCommand]
    private Task OpenShellHereAsync()
    {
        // A login shell in the site's folder, in a terminal.
        return RunTerminalAsync(IsWindows ? "powershell -NoLogo" : "exec bash -l", "Shell");
    }

    // ---------- run ----------

    [RelayCommand]
    private void UseSuggestion(CommandSuggestion? s)
    {
        if (s is not null) CommandText = s.Command;
    }

    [RelayCommand]
    private void LoadSaved(SavedCommand? c)
    {
        if (c is null) return;
        CommandText = c.Command;
        if (c.Folder != FolderOrHome) SelectFolder(c.Folder);
    }

    [RelayCommand]
    private async Task RunSavedAsync(SavedCommand? c)
    {
        if (c is null || IsRunning) return;
        CommandText = c.Command;
        SelectFolder(c.Folder);
        if (c.InTerminal) { await RunTerminalAsync(c.Command, c.Name, c.AskFirst); return; }
        await RunInternalAsync(c.Command, c.Name, c.AskFirst);
    }

    private bool CanRun() => !IsRunning && CommandText.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        var command = CommandText.Trim();
        if (CommandScript.NeedsTerminal(command))
        {
            var choice = _owner.Dialogs.Ask("Needs a terminal?",
                "This command may ask for a password or need a full screen (sudo, top, nano, tail -f ...). Output here can't answer prompts.",
                "Run in terminal", "Run here anyway");
            if (choice == DialogChoice.Primary) { await RunTerminalAsync(command, "Command"); return; }
            if (choice != DialogChoice.Secondary) return;
        }
        await RunInternalAsync(command, null, askFirst: false);
    }

    private bool Confirmed(string command, bool askFirst)
    {
        bool risky = CommandScript.LooksRisky(command);
        if (!askFirst && !risky) return true;
        var where = FolderOrHome.Length == 0 ? "the home folder" : FolderOrHome;
        return _owner.Dialogs.Confirm(risky ? "Run a risky command?" : "Run command?",
            $"On {_host.Alias}, in {where}:\n\n{command}" +
            (risky ? "\n\n⚠ This looks like it deletes, overwrites or restarts something. It can't be undone from here." : ""),
            "Run", danger: risky);
    }

    private async Task RunInternalAsync(string command, string? name, bool askFirst)
    {
        if (IsRunning || command.Length == 0 || !_host.CanConnect) return;
        if (!Confirmed(command, askFirst)) return;

        var folder = FolderOrHome;
        IsRunning = true;
        Failed = false;
        Error = null;
        Hint = null;
        _truncated = false;
        lock (_buffer) _buffer.Clear();
        Output = "";
        Status = $"Running{(name is null ? "" : " " + name)} …";
        AppendLine($"$ {(folder.Length > 0 ? $"cd {folder} && " : "")}{command.Replace("\r\n", "\n").Replace("\n", "\n  ")}");
        _flush.Start();

        _cts = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        string? preview = null;
        int exit;
        try
        {
            preview = await _owner.Session.WritePreviewAsync();
            exit = await _owner.Session.Cli.StreamRemoteAsync(_host.Alias, preview,
                CommandScript.RemoteCommand(folder, command, IsWindows, inApp: true), AppendLine, TimeSpan.FromMinutes(30), _cts.Token);
        }
        catch (Exception ex)
        {
            exit = -2;
            AppendLine(ex.Message);
        }
        finally
        {
            try { if (preview is not null) File.Delete(preview); } catch { /* temp file */ }
            _cts.Dispose();
            _cts = null;
        }
        watch.Stop();
        _flush.Stop();
        FlushOutput();

        var seconds = watch.Elapsed.TotalSeconds < 60 ? $"{watch.Elapsed.TotalSeconds:0.0} s" : $"{watch.Elapsed:m\\:ss} min";
        Failed = exit != 0;
        Status = exit switch
        {
            0 => $"✓ Done · {seconds} · {DateTime.Now:HH:mm}",
            -1 => $"Stopped · {seconds}",
            97 => "Folder not found",
            255 => "Couldn't connect",
            _ => $"Exit code {exit} · {seconds}",
        };
        Hint = ExplainFailure(exit);
        IsRunning = false;
    }

    private string? ExplainFailure(int exit)
    {
        string text;
        lock (_buffer) text = Output;
        if (exit == 97) return $"The folder {FolderOrHome} doesn't exist on the server (or this login can't open it).";
        if (exit == 255) return RemoteShell.LoginProblem(text, _owner.Session.Cli.UsesSavedPassword(_host.Alias)) ?? "ssh couldn't log in. Press Test on the host to see why.";
        if (text.Contains("bash: not found") || text.Contains("bash: command not found") || text.Contains("'bash' is not recognized"))
            return IsWindows ? null : "This server has no bash (or it's Windows). For Windows servers set the device type to Windows on the Settings tab.";
        if (text.Contains("sudo: a terminal is required") || text.Contains("sudo: a password is required"))
            return "sudo wants a password: use Run in terminal for this command.";
        return null;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _cts?.Cancel();

    [RelayCommand(CanExecute = nameof(CanRunTerminal))]
    private Task RunInTerminalAsync() => RunTerminalAsync(CommandText.Trim(), "Command");

    private bool CanRunTerminal() => CommandText.Trim().Length > 0;

    private async Task RunTerminalAsync(string command, string title, bool askFirst = false)
    {
        if (command.Length == 0 || !_host.CanConnect) return;
        if (!Confirmed(command, askFirst)) return;
        try
        {
            if (!await _owner.EnsureSavedAsync(_host, "open the terminal")) return;
            _owner.Session.Cli.RunCommandInTerminal($"{title} — {_host.Alias}", _host.Alias, _owner.Session.SshFlagPath, FolderOrHome, command, IsWindows);
        }
        catch (Exception ex)
        {
            _owner.Toast.Error(ex.Message);
        }
    }

    // ---------- saved commands ----------

    [RelayCommand(CanExecute = nameof(CanRunTerminal))]
    private void Save()
    {
        var command = CommandText.Trim();
        var model = new SaveCommandModel
        {
            Name = FirstWords(command),
            ForThisFolder = FolderOrHome.Length > 0,
            FolderText = FolderOrHome.Length > 0 ? FolderOrHome : "home folder",
            AskFirst = CommandScript.LooksRisky(command),
            InTerminal = CommandScript.NeedsTerminal(command),
        };
        if (!_owner.Dialogs.ShowForm("Save command", new SaveCommandView { DataContext = model }, "Save",
                () => model.Name.Trim().Length == 0 ? "Give it a name." : null)) return;

        var list = _owner.State.CommandsFor(_host.Alias);
        var folder = model.ForThisFolder ? FolderOrHome : "";
        list.RemoveAll(c => c.Name.Equals(model.Name.Trim(), StringComparison.OrdinalIgnoreCase) && c.Folder == folder);
        list.Add(new SavedCommand { Name = model.Name.Trim(), Command = command, Folder = folder, AskFirst = model.AskFirst, InTerminal = model.InTerminal });
        _owner.SaveState();
        RefreshSavedAndSuggestions();
        _owner.Toast.Success($"Saved \"{model.Name.Trim()}\".");
    }

    [RelayCommand]
    private void DeleteSaved(SavedCommand? c)
    {
        if (c is null) return;
        if (!_owner.Dialogs.Confirm("Delete saved command", $"Delete \"{c.Name}\"?\n\n{c.Command}", "Delete", danger: true)) return;
        _owner.State.CommandsFor(_host.Alias).Remove(c);
        _owner.SaveState();
        RefreshSavedAndSuggestions();
    }

    // ---------- output ----------

    [RelayCommand]
    private void CopyOutput()
    {
        if (Output.Length > 0) Clipboard.SetText(Output);
        _owner.Toast.Success("Output copied.");
    }

    [RelayCommand]
    private void ClearOutput()
    {
        if (IsRunning) return;
        Output = "";
        Status = "";
        Hint = null;
    }

    private void AppendLine(string line)
    {
        lock (_buffer)
        {
            if (_buffer.Length + Output.Length > MaxOutputChars) { _truncated = true; return; }
            _buffer.Append(line).Append('\n');
        }
    }

    private void FlushOutput()
    {
        string chunk;
        lock (_buffer)
        {
            if (_buffer.Length == 0) return;
            chunk = _buffer.ToString();
            _buffer.Clear();
        }
        Output += chunk;
        if (_truncated && !Output.EndsWith("[output cut]\n")) Output += "… [output cut]\n";
    }

    private void SelectFolder(string folder)
    {
        var site = Sites.FirstOrDefault(s => (s.IsHome ? "" : s.Entry.Folder) == folder);
        if (site is not null) SelectedSite = site;
        else Folder = folder;
    }

    private static string FirstWords(string command)
    {
        var first = command.Replace("\r\n", "\n").Split('\n')[0];
        return first.Length <= 40 ? first : first[..40] + "…";
    }
}

public sealed partial class SiteModel : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _folder = "";

    public string? Validate()
    {
        var f = Folder.Trim();
        if (f.Length == 0) return "Enter the folder on the server, for example /var/www/example.com.";
        if (!(f.StartsWith('/') || f.StartsWith('~') || (f.Length >= 2 && f[1] == ':'))) return "Use a full path, like /var/www/site or ~/public_html.";
        if (f.Contains('\n')) return "One folder only.";
        return null;
    }
}

public sealed partial class SaveCommandModel : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private bool _forThisFolder;
    [ObservableProperty] private bool _askFirst;
    [ObservableProperty] private bool _inTerminal;
    public string FolderText { get; init; } = "";
}

public sealed partial class VhostRow : ObservableObject
{
    public VhostRow(SiteEntry site, bool alreadyAdded)
    {
        Site = site;
        AlreadyAdded = alreadyAdded;
        _addPath = !alreadyAdded;
    }

    public SiteEntry Site { get; }
    public bool AlreadyAdded { get; }
    public bool CanAddPath => !AlreadyAdded;
    public string Status => AlreadyAdded ? "in list" : "";
    public string OwnerText => Site.Owner.Length == 0 ? "" : "owner " + Site.Owner;

    [ObservableProperty] private bool _addPath;
    [ObservableProperty] private bool _newConnection;
}

public sealed partial class VhostScanModel : ObservableObject
{
    public VhostScanModel(string alias, string user, IEnumerable<VhostRow> rows)
    {
        Alias = alias;
        User = user;
        foreach (var r in rows) Rows.Add(r);
        var owners = Rows.Select(r => r.Site.Owner).Where(o => o.Length > 0 && o != "root" && o != user).Distinct().ToList();
        OwnerHint = owners.Count == 0 ? null : string.Join(", ", owners);
    }

    public string Alias { get; }
    public string User { get; }
    public ObservableCollection<VhostRow> Rows { get; } = new();
    public string? OwnerHint { get; }
    public bool HasOwnerOption => OwnerHint is not null;

    public string Intro => $"Found {Rows.Count} site{(Rows.Count == 1 ? "" : "s")} on {Alias}. " +
                           "Add path puts it in the Commands tab's site list. New connection adds a host to your list that logs in like " +
                           $"{Alias} and opens in that folder (saved only when you press Save).";

    [ObservableProperty] private bool _loginAsOwner;

    [RelayCommand] private void SelectAllPaths() { foreach (var r in Rows.Where(r => r.CanAddPath)) r.AddPath = true; }
    [RelayCommand] private void SelectNoPaths() { foreach (var r in Rows) r.AddPath = false; }
}