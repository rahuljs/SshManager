using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Services;
using SshManager.Core.Config;
using SshManager.Core.Diff;
using SshManager.Core.State;
using SshManager.Core.Tools;
using Wpf.Ui.Controls;

namespace SshManager.App.ViewModels;

/// <param name="StatePath">Other settings file (--state); null = %APPDATA%\SshManager\state.json.</param>
/// <param name="SshPath">Other ssh program (--ssh), used by the screenshot demo; null = Windows OpenSSH.</param>
public sealed record StartupOptions(string? ConfigPath, string SshDirectory, string? StatePath = null, string? SshPath = null);

public sealed record NavItem(string Title, SymbolRegular Icon, object Page)
{
    /// <summary>What screen readers say for this row.</summary>
    public override string ToString() => Title;
}

/// <summary>Window-level state: navigation, save/undo, external changes, quick-connect palette.</summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private readonly AppStateStore _store;
    private FileSystemWatcher? _watcher;

    public ShellViewModel(StartupOptions options, Action<string> applyTheme)
    {
        _store = new AppStateStore(options.StatePath);
        State = _store.Load();
        Session = new ConfigSession(options.ConfigPath, options.SshDirectory, new OpenSshCli(options.SshPath)
        {
            // Saved passwords (opt-in per host) are answered by this same exe acting as ssh's SSH_ASKPASS helper.
            AskPassProgram = Environment.ProcessPath,
            HasSavedPassword = alias => CredentialStore.Exists(alias),
        });
        Hosts = new HostsViewModel(Session, State, SaveState, Toast, Dialogs);
        Hosts.SaveConfig = () => SaveCommand.ExecuteAsync(null);
        Settings = new SettingsViewModel(State, SaveState, Session, _store.Path, applyTheme, () => CheckForUpdatesAsync(manual: true));
        Keys = new KeysViewModel(Session, Toast, Dialogs, Hosts);
        Tunnels = new TunnelsViewModel(Session, State, SaveState, Toast, Dialogs, Hosts);
        Sites = new SitesViewModel(Hosts);
        Dashboard = new DashboardViewModel(Hosts, host => { Hosts.SearchText = ""; Hosts.SelectedHost = host; ShowHosts(); });

        Pages =
        [
            new NavItem("Hosts", SymbolRegular.Server24, Hosts),
            new NavItem("Sites", SymbolRegular.Globe24, Sites),
            new NavItem("Dashboard", SymbolRegular.Board24, Dashboard),
            new NavItem("Keys", SymbolRegular.Key24, Keys),
            new NavItem("Tunnels", SymbolRegular.ArrowSwap24, Tunnels),
            new NavItem("Settings", SymbolRegular.Settings24, Settings),
        ];
        _selectedPage = Pages[0];

        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConfigSession.IsDirty)) OnPropertyChanged(nameof(WindowTitle));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        };

        Session.Load();
        Settings.RefreshPaths();
        StartWatching();
    }

    public AppState State { get; }
    public ConfigSession Session { get; }
    public ToastService Toast { get; } = new();
    public DialogService Dialogs { get; } = new();
    public HostsViewModel Hosts { get; }
    public SettingsViewModel Settings { get; }
    public KeysViewModel Keys { get; }
    public TunnelsViewModel Tunnels { get; }
    public DashboardViewModel Dashboard { get; }
    public SitesViewModel Sites { get; }

    partial void OnSelectedPageChanged(NavItem value)
    {
        if (value.Page == Dashboard) Dashboard.Sync();
        if (value.Page == Sites) Sites.Sync();
    }

    /// <summary>Connect by alias (tray menu, palette). Uses the host list so recents/state update too.</summary>
    public void ConnectAlias(string alias)
    {
        var item = Hosts.Hosts.FirstOrDefault(h => h.CanConnect && h.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase));
        if (item is not null) Hosts.ConnectCommand.Execute(item);
    }

    public IReadOnlyList<string> FavoriteAliases
        => Hosts.Hosts.Where(h => h.IsFavorite).Select(h => h.Alias).ToList();

    public IReadOnlyList<string> RecentAliases
        => State.Recent.Select(r => r.Alias).Where(a => Hosts.Hosts.Any(h => h.CanConnect && h.Alias.Equals(a, StringComparison.OrdinalIgnoreCase))).ToList();
    public ObservableCollection<NavItem> Pages { get; }

    [ObservableProperty] private NavItem _selectedPage;
    [ObservableProperty] private bool _externalChange;
    [ObservableProperty] private bool _isSaving;

    public string WindowTitle => "SSH Manager" + (Session.IsDirty ? "  •  unsaved changes" : "");

    public void ShowHosts() => SelectedPage = Pages[0];

    // ---------- update notification (notify only) ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateText))]
    private ReleaseInfo? _availableUpdate;

    public string UpdateText => AvailableUpdate is { } u ? $"SSH Manager {u.Version.ToString(3)} is available (you have {AppInfo.VersionText})." : "";

    /// <summary>Asks GitHub for the latest release. Automatic checks run at most once a day and respect the setting.</summary>
    public async Task<string> CheckForUpdatesAsync(bool manual)
    {
        var settings = State.Settings;
        if (!manual && (!settings.CheckForUpdates || settings.LastUpdateCheck is { } last && DateTime.Now - last < TimeSpan.FromHours(20)))
            return "";
        var latest = await ReleaseCheck.GetLatestAsync(AppInfo.Version);
        settings.LastUpdateCheck = DateTime.Now;
        SaveState();
        if (latest is null) return "Could not reach GitHub, or no release has been published yet.";
        if (!ReleaseCheck.IsNewer(latest.Version, AppInfo.Version)) return $"You have the latest version ({AppInfo.VersionText}).";
        if (manual || settings.SkippedVersion != latest.Tag) AvailableUpdate = latest;
        return $"Version {latest.Version.ToString(3)} is available.";
    }

    [RelayCommand]
    private void DownloadUpdate()
    {
        if (AvailableUpdate is { } u) OpenUrl(u.SetupUrl ?? u.PageUrl);
    }

    [RelayCommand]
    private void ReleaseNotes()
    {
        if (AvailableUpdate is { } u) OpenUrl(u.PageUrl);
    }

    [RelayCommand]
    private void DismissUpdate()
    {
        if (AvailableUpdate is { } u) { State.Settings.SkippedVersion = u.Tag; SaveState(); }
        AvailableUpdate = null;
    }

    public static void OpenUrl(string url)
    {
        if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    public void SaveState()
    {
        try { _store.Save(State); }
        catch (IOException) { /* state is a convenience; never block the user on it */ }
    }

    // ---------- save / undo ----------

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!Session.IsDirty)
        {
            Toast.Show("Nothing to save.");
            return;
        }

        if (State.Settings.ReviewBeforeSave)
        {
            var diffs = Session.Sources.Where(s => s.IsDirty)
                .Select(s => new FileDiff(s.File.ConfigPath, TextDiff.Compute(s.File.SavedText, s.Document.ToText())))
                .ToList();
            if (!Dialogs.ReviewChanges(diffs)) return;
        }

        bool force = false;
        if (Session.ChangedOnDisk())
        {
            if (!Dialogs.Confirm("Config changed on disk",
                    "Another program changed the config since it was loaded.\n\nOverwrite it with your version? A backup of the current file is made first.",
                    "Overwrite", danger: true)) return;
            force = true;
        }

        IsSaving = true;
        try
        {
            var outcome = await Session.SaveAsync(force);
            if (outcome.Success)
            {
                ExternalChange = false;
                SaveState(); // extras that came with an import are kept once the config is
                Toast.Success(outcome.Message);
            }
            else
            {
                Dialogs.Info("Not saved", outcome.Message);
            }
        }
        catch (ConfigChangedOnDiskException ex)
        {
            Toast.Error(ex.Message + " Try saving again.");
        }
        catch (Exception ex)
        {
            Dialogs.Info("Save failed", ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Session.Undo();
    private bool CanUndo() => Session.CanUndo;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Session.Redo();
    private bool CanRedo() => Session.CanRedo;

    [RelayCommand]
    private void Reload()
    {
        if (Session.IsDirty && !Dialogs.Confirm("Reload", "Discard unsaved changes and reload from disk?", "Discard and reload", danger: true))
            return;
        Session.Load();
        Settings.RefreshPaths();
        ExternalChange = false;
        Toast.Show("Reloaded from disk.");
    }

    // ---------- external changes ----------

    private void StartWatching()
    {
        var dir = Session.Main.File.Directory;
        if (!Directory.Exists(dir)) return;
        _watcher = new FileSystemWatcher(dir)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += OnFileEvent;
        _watcher.Created += OnFileEvent;
        _watcher.Deleted += OnFileEvent;
        _watcher.Renamed += OnFileEvent;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (e.Name?.Contains(".sshmanager") == true || e.Name?.Contains(".bak-") == true) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!Session.ChangedOnDisk()) return; // our own save, or a file we don't track
            if (Session.IsDirty)
            {
                ExternalChange = true;
            }
            else
            {
                Session.Load();
                Settings.RefreshPaths();
                Toast.Show("Config changed outside SSH Manager — reloaded.");
            }
        });
    }

    // ---------- quick-connect palette (Ctrl+K) ----------

    [ObservableProperty] private bool _isPaletteOpen;
    [ObservableProperty] private string _paletteQuery = "";
    [ObservableProperty] private HostItemViewModel? _paletteSelection;
    public ObservableCollection<HostItemViewModel> PaletteResults { get; } = new();

    partial void OnPaletteQueryChanged(string value) => UpdatePalette();

    [RelayCommand]
    public void OpenPalette()
    {
        PaletteQuery = "";
        UpdatePalette();
        IsPaletteOpen = true;
    }

    [RelayCommand]
    public void ClosePalette() => IsPaletteOpen = false;

    [RelayCommand]
    public void PaletteConnect()
    {
        var target = PaletteSelection ?? PaletteResults.FirstOrDefault();
        IsPaletteOpen = false;
        if (target is not null && Hosts.ConnectCommand.CanExecute(target)) Hosts.ConnectCommand.Execute(target);
    }

    public void MovePaletteSelection(int delta)
    {
        if (PaletteResults.Count == 0) return;
        int i = PaletteSelection is null ? -1 : PaletteResults.IndexOf(PaletteSelection);
        PaletteSelection = PaletteResults[Math.Clamp(i + delta, 0, PaletteResults.Count - 1)];
    }

    private void UpdatePalette()
    {
        var q = PaletteQuery.Trim();
        var recentRank = State.Recent.Select((r, i) => (r.Alias, i)).ToDictionary(x => x.Alias, x => x.i, StringComparer.OrdinalIgnoreCase);

        var ranked = Hosts.Hosts.Where(h => h.CanConnect)
            .Select(h => (Host: h, Score: q.Length == 0 ? 0 : FuzzyScore(q, h.Alias, h.Block.Get("HostName"))))
            .Where(x => x.Score >= 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => recentRank.GetValueOrDefault(x.Host.Alias, int.MaxValue))
            .ThenByDescending(x => x.Host.IsFavorite)
            .Take(8)
            .Select(x => x.Host)
            .ToList();

        PaletteResults.Clear();
        foreach (var h in ranked) PaletteResults.Add(h);
        PaletteSelection = PaletteResults.FirstOrDefault();
    }

    /// <summary>-1 = no match. Prefix beats substring beats in-order letters.</summary>
    public static int FuzzyScore(string query, string alias, string? hostName)
    {
        int best = -1;
        foreach (var text in new[] { alias, hostName ?? "" })
        {
            if (text.Length == 0) continue;
            if (text.StartsWith(query, StringComparison.OrdinalIgnoreCase)) best = Math.Max(best, 300 - text.Length);
            else if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) best = Math.Max(best, 200 - text.Length);
            else if (IsSubsequence(query, text)) best = Math.Max(best, 100 - text.Length);
        }
        return best;
    }

    private static bool IsSubsequence(string query, string text)
    {
        int i = 0;
        foreach (var c in text)
            if (i < query.Length && char.ToLowerInvariant(c) == char.ToLowerInvariant(query[i])) i++;
        return i == query.Length;
    }

    public void Dispose() => _watcher?.Dispose();
}
