using System.Text.Json;
using SshManager.Core.Remote;
using SshManager.Core.Tunnels;

namespace SshManager.Core.State;

public sealed record RecentEntry(string Alias, DateTime When);
public sealed record TestRecord(bool Success, DateTime When, string Message);
public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);

public sealed class AppSettings
{
    public bool ReviewBeforeSave { get; set; } = true;

    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";
    public bool CloseToTray { get; set; }
    public bool StartWithWindows { get; set; }
    public bool QuickConnectHotkey { get; set; } = true;

    /// <summary>Ask GitHub for the latest release at startup (at most once a day). Notify only.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Dashboard shows (and checks) only ★ favourite hosts.</summary>
    public bool DashboardFavoritesOnly { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>A version the user dismissed; not announced again.</summary>
    public string? SkippedVersion { get; set; }
}

/// <summary>UI state kept in %APPDATA%\SshManager\state.json — never in the ssh config.</summary>
public sealed class AppState
{
    public List<string> Favorites { get; set; } = new();
    public List<RecentEntry> Recent { get; set; } = new();
    public Dictionary<string, TestRecord> LastTests { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public WindowPlacement? Window { get; set; }
    public double HostListWidth { get; set; } = 320;
    public string? LastSelectedHost { get; set; }
    public List<TunnelSpec> Tunnels { get; set; } = new();
    public AppSettings Settings { get; set; } = new();

    /// <summary>alias → "Linux" / "Windows". Missing means Any (detect automatically).</summary>
    public Dictionary<string, string> DeviceTypes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>alias → websites/folders on that server (found or added by hand).</summary>
    public Dictionary<string, List<SiteEntry>> Sites { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>alias → saved commands.</summary>
    public Dictionary<string, List<SavedCommand>> Commands { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>alias → folder that Connect opens in (empty/missing = the login's home folder).</summary>
    public Dictionary<string, string> StartFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>alias → last vhost scan (Sites page). Kept apart from Sites so a scan never clutters a host's own list.</summary>
    public Dictionary<string, SiteScan> SiteScans { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<SiteEntry> SitesFor(string alias) => Sites.TryGetValue(alias, out var l) ? l : Sites[alias] = new();
    public List<SavedCommand> CommandsFor(string alias) => Commands.TryGetValue(alias, out var l) ? l : Commands[alias] = new();

    public DeviceType GetDeviceType(string alias)
        => DeviceTypes.TryGetValue(alias, out var t) && Enum.TryParse<DeviceType>(t, true, out var type) ? type : DeviceType.Any;

    public void SetDeviceType(string alias, DeviceType type)
    {
        if (type == DeviceType.Any) DeviceTypes.Remove(alias);
        else DeviceTypes[alias] = type.ToString();
    }

    public bool IsFavorite(string alias) => Favorites.Contains(alias, StringComparer.OrdinalIgnoreCase);

    public void ToggleFavorite(string alias)
    {
        if (IsFavorite(alias)) Favorites.RemoveAll(a => a.Equals(alias, StringComparison.OrdinalIgnoreCase));
        else Favorites.Add(alias);
    }

    public void AddRecent(string alias, int keep = 8)
    {
        Recent.RemoveAll(r => r.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, new RecentEntry(alias, DateTime.Now));
        if (Recent.Count > keep) Recent.RemoveRange(keep, Recent.Count - keep);
    }

    /// <summary>Keeps favourites, recents and test results attached to a host after a rename.</summary>
    public void RenameAlias(string oldAlias, string newAlias)
    {
        if (string.Equals(oldAlias, newAlias, StringComparison.OrdinalIgnoreCase)) return;
        for (int i = 0; i < Favorites.Count; i++)
            if (Favorites[i].Equals(oldAlias, StringComparison.OrdinalIgnoreCase)) Favorites[i] = newAlias;
        for (int i = 0; i < Recent.Count; i++)
            if (Recent[i].Alias.Equals(oldAlias, StringComparison.OrdinalIgnoreCase)) Recent[i] = Recent[i] with { Alias = newAlias };
        if (LastTests.Remove(oldAlias, out var test)) LastTests[newAlias] = test;
        if (DeviceTypes.Remove(oldAlias, out var type)) DeviceTypes[newAlias] = type;
        if (Sites.Remove(oldAlias, out var sites)) Sites[newAlias] = sites;
        if (Commands.Remove(oldAlias, out var commands)) Commands[newAlias] = commands;
        if (StartFolders.Remove(oldAlias, out var start)) StartFolders[newAlias] = start;
        if (SiteScans.Remove(oldAlias, out var scan)) SiteScans[newAlias] = scan;
    }
}

/// <summary>Sites found on a server by its last scan.</summary>
public sealed class SiteScan
{
    public DateTime When { get; set; }
    public List<SiteEntry> Sites { get; set; } = new();
}

public sealed class AppStateStore(string? path = null)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string Path { get; } = path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SshManager", "state.json");

    public AppState Load()
    {
        try
        {
            if (!File.Exists(Path)) return new AppState();
            var state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(Path), Options) ?? new AppState();
            // Dictionary comparer is not serialized; restore case-insensitive lookups.
            state.LastTests = new Dictionary<string, TestRecord>(state.LastTests, StringComparer.OrdinalIgnoreCase);
            state.DeviceTypes = new Dictionary<string, string>(state.DeviceTypes ?? new(), StringComparer.OrdinalIgnoreCase);
            state.Sites = new Dictionary<string, List<SiteEntry>>(state.Sites ?? new(), StringComparer.OrdinalIgnoreCase);
            state.Commands = new Dictionary<string, List<SavedCommand>>(state.Commands ?? new(), StringComparer.OrdinalIgnoreCase);
            state.StartFolders = new Dictionary<string, string>(state.StartFolders ?? new(), StringComparer.OrdinalIgnoreCase);
            state.SiteScans = new Dictionary<string, SiteScan>(state.SiteScans ?? new(), StringComparer.OrdinalIgnoreCase);
            return state;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppState(); // a broken state file must never stop the app
        }
    }

    public void Save(AppState state)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Options));
        File.Move(temp, Path, overwrite: true);
    }
}
