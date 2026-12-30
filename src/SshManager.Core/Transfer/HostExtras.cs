using System.Text.Json;
using SshManager.Core.Remote;
using SshManager.Core.State;
using SshManager.Core.Tunnels;

namespace SshManager.Core.Transfer;

/// <summary>What SSH Manager itself remembers about one host (never part of the ssh config; never a password).</summary>
public sealed class HostExtras
{
    public bool Favorite { get; set; }
    /// <summary>"Linux" / "Windows", or null for automatic.</summary>
    public string? DeviceType { get; set; }
    public string? StartFolder { get; set; }
    public List<SiteEntry> Sites { get; set; } = new();
    public List<SavedCommand> Commands { get; set; } = new();
    public List<TunnelSpec> Tunnels { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => !Favorite && DeviceType is null && StartFolder is null && Sites.Count == 0 && Commands.Count == 0 && Tunnels.Count == 0;

    /// <summary>A deep copy of everything kept for <paramref name="alias"/>.</summary>
    public static HostExtras Of(AppState state, string alias) => new HostExtras
    {
        Favorite = state.IsFavorite(alias),
        DeviceType = state.DeviceTypes.GetValueOrDefault(alias),
        StartFolder = state.StartFolders.GetValueOrDefault(alias),
        Sites = state.Sites.GetValueOrDefault(alias) ?? new(),
        Commands = state.Commands.GetValueOrDefault(alias) ?? new(),
        Tunnels = state.Tunnels.Where(t => t.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase)).ToList(),
    }.Copy();

    public HostExtras Copy() => JsonSerializer.Deserialize<HostExtras>(JsonSerializer.Serialize(this))!;

    /// <summary>Makes the state for <paramref name="alias"/> exactly this (used to undo and redo an import).</summary>
    public void Restore(AppState state, string alias)
    {
        var copy = Copy();
        if (state.IsFavorite(alias) != copy.Favorite) state.ToggleFavorite(alias);
        Put(state.DeviceTypes, copy.DeviceType);
        Put(state.StartFolders, copy.StartFolder);
        Put(state.Sites, copy.Sites.Count == 0 ? null : copy.Sites);
        Put(state.Commands, copy.Commands.Count == 0 ? null : copy.Commands);
        state.Tunnels.RemoveAll(t => t.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase));
        state.Tunnels.AddRange(copy.Tunnels);

        void Put<T>(Dictionary<string, T> map, T? value) where T : class
        {
            if (value is null) map.Remove(alias);
            else map[alias] = value;
        }
    }

    /// <summary>Adds this to what the host already has: nothing of yours is removed, and duplicates are skipped.</summary>
    public void MergeInto(AppState state, string alias)
    {
        var mine = Of(state, alias);
        var add = Copy();
        mine.Favorite |= add.Favorite;
        mine.DeviceType = add.DeviceType ?? mine.DeviceType;
        mine.StartFolder = add.StartFolder ?? mine.StartFolder;
        foreach (var s in add.Sites)
            if (!mine.Sites.Any(m => m.Folder == s.Folder)) mine.Sites.Add(s);
        foreach (var c in add.Commands)
            if (!mine.Commands.Any(m => SameCommand(m, c))) mine.Commands.Add(c);
        foreach (var t in add.Tunnels)
        {
            if (mine.Tunnels.Any(m => m.Summary == t.Summary)) continue;
            t.Id = Guid.NewGuid().ToString("N");
            t.Alias = alias;
            mine.Tunnels.Add(t);
        }
        mine.Restore(state, alias);
    }

    /// <summary>True when merging would change something.</summary>
    public bool AddsTo(AppState state, string alias)
    {
        var mine = Of(state, alias);
        return Favorite && !mine.Favorite
               || DeviceType is not null && DeviceType != mine.DeviceType
               || StartFolder is not null && StartFolder != mine.StartFolder
               || Sites.Any(s => !mine.Sites.Any(m => m.Folder == s.Folder))
               || Commands.Any(c => !mine.Commands.Any(m => SameCommand(m, c)))
               || Tunnels.Any(t => !mine.Tunnels.Any(m => m.Summary == t.Summary));
    }

    private static bool SameCommand(SavedCommand a, SavedCommand b) => a.Command == b.Command && a.Folder == b.Folder;

    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Favorite) parts.Add("favourite");
            if (DeviceType is not null) parts.Add(DeviceType);
            if (StartFolder is not null) parts.Add("start folder " + StartFolder);
            Count(Sites.Count, "site");
            Count(Commands.Count, "saved command");
            Count(Tunnels.Count, "tunnel");
            return string.Join(", ", parts);

            void Count(int n, string what) { if (n > 0) parts.Add($"{n} {what}{(n == 1 ? "" : "s")}"); }
        }
    }

    /// <summary>
    /// Makes extras from a file safe to keep: no odd device types, no folders that could smuggle in shell or cmd syntax,
    /// and every saved command asks before it runs.
    /// </summary>
    internal HostExtras Cleaned()
    {
        DeviceType = DeviceType is "Linux" or "Windows" ? DeviceType : null;
        StartFolder = SafeFolder(StartFolder) && StartFolder!.Trim().Length > 0 ? StartFolder.Trim() : null;
        Sites = (Sites ?? new()).Where(s => s is { Folder.Length: > 0 } && SafeFolder(s.Folder)).ToList();
        foreach (var s in Sites)
        {
            s.Name ??= "";
            s.Kinds ??= new();
            s.Aliases ??= new();
            s.Source ??= "manual";
            // The owner can become a login name (new connection as the folder's owner).
            s.Owner = s.Owner is { Length: > 0 } o && !o.StartsWith('-') && o.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-') ? o : "";
        }
        Commands = (Commands ?? new()).Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Command) && (string.IsNullOrEmpty(c.Folder) || SafeFolder(c.Folder))).ToList();
        foreach (var c in Commands)
        {
            c.Name ??= "";
            c.Folder ??= "";
            c.AskFirst = true;
        }
        Tunnels = (Tunnels ?? new()).Where(t => t is not null).ToList();
        foreach (var t in Tunnels)
        {
            t.Name ??= "";
            t.LocalForwards = Clean(t.LocalForwards);
            t.RemoteForwards = Clean(t.RemoteForwards);
            t.DynamicForwards = Clean(t.DynamicForwards);
        }
        Tunnels.RemoveAll(t => t.LocalForwards.Count + t.RemoteForwards.Count + t.DynamicForwards.Count == 0);
        return this;

        static List<string> Clean(List<string>? list) => (list ?? new()).Where(f => !string.IsNullOrWhiteSpace(f) && !f.TrimStart().StartsWith('-')).ToList();
    }

    private static bool SafeFolder(string? folder)
        => folder is not null && !folder.StartsWith('-') && !folder.Any(c => char.IsControl(c) || "\"%&|<>^$`".Contains(c));
}
