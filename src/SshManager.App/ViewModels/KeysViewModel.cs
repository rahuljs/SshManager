using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Dialogs;
using SshManager.App.Services;
using SshManager.Core.Config;
using SshManager.Core.Keys;

namespace SshManager.App.ViewModels;

/// <summary>One key card on the Keys page.</summary>
public sealed class KeyItemViewModel(KeyInfo info, IReadOnlyList<string> usedBy)
{
    public KeyInfo Info { get; } = info;
    public IReadOnlyList<string> UsedBy { get; } = usedBy;

    public string Name => Info.Name;
    public string Summary => Info.Summary;
    public string? Fingerprint => Info.Fingerprint;
    public string? Comment => string.IsNullOrEmpty(Info.Comment) ? null : Info.Comment;
    public bool IsPutty => Info.Format == KeyFormat.Putty;
    public bool MissingPublic => !IsPutty && !Info.HasPublic;
    public bool HasPassphrase => Info.HasPassphrase == true;
    public bool IsUnused => UsedBy.Count == 0;
    public bool HasPermissionProblem => Info.PermissionProblems.Count > 0;
    public string PermissionText => "Readable by: " + string.Join(", ", Info.PermissionProblems);
    public string UsedByText => UsedBy.Count == 0 ? "Not used by any host" : "Used by " + string.Join(", ", UsedBy);
    public bool CanUsePublic => !IsPutty && Info.HasPublic;
}

public sealed record MissingKey(string Path, string Hosts);

public sealed partial class KeysViewModel : ObservableObject
{
    private readonly ConfigSession _session;
    private readonly KeyService _keys;
    private readonly ToastService _toast;
    private readonly DialogService _dialogs;
    private readonly HostsViewModel _hosts;

    public KeysViewModel(ConfigSession session, ToastService toast, DialogService dialogs, HostsViewModel hosts)
    {
        _session = session;
        _keys = new KeyService(session.Cli, session.SshDirectory);
        _toast = toast;
        _dialogs = dialogs;
        _hosts = hosts;
    }

    public ObservableCollection<KeyItemViewModel> Keys { get; } = new();
    public ObservableCollection<MissingKey> MissingKeys { get; } = new();

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loadedOnce;

    public bool HasMissingKeys => MissingKeys.Count > 0;
    public bool IsEmpty => LoadedOnce && Keys.Count == 0;

    /// <summary>Called when the page is shown; the first load is lazy because it runs ssh-keygen per key.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (!LoadedOnce) await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var infos = await _keys.ListAsync();
            var usage = HostsByKeyPath();

            Keys.Clear();
            foreach (var info in infos)
                Keys.Add(new KeyItemViewModel(info, usage.GetValueOrDefault(Path.GetFullPath(info.PrivatePath)) ?? []));

            MissingKeys.Clear();
            foreach (var (path, hosts) in usage.Where(kv => !File.Exists(kv.Key)))
                MissingKeys.Add(new MissingKey(path, string.Join(", ", hosts)));

            LoadedOnce = true;
            OnPropertyChanged(nameof(HasMissingKeys));
            OnPropertyChanged(nameof(IsEmpty));
            _hosts.ReloadKeys();
        }
        catch (Exception ex)
        {
            _toast.Error("Could not list keys: " + ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Full key path → aliases of hosts whose IdentityFile points at it.</summary>
    private Dictionary<string, List<string>> HostsByKeyPath()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, block) in _session.AllBlocks)
        {
            foreach (var identity in block.GetAll("IdentityFile"))
            {
                if (identity.Contains('%') || identity.Contains('$')) continue;
                var path = HostValidator.ExpandPath(identity.Trim('"'), _session.SshDirectory);
                if (!map.TryGetValue(path, out var list)) map[path] = list = new List<string>();
                var name = block.IsMatch ? "Match " + block.Patterns : block.Alias;
                if (!list.Contains(name)) list.Add(name);
            }
        }
        return map;
    }

    // ---------- generate ----------

    [RelayCommand]
    private async Task GenerateAsync()
    {
        var model = new GenerateKeyModel(
            _hosts.Hosts.Where(h => h.CanConnect).Select(h => h.Alias).ToList(),
            $"{Environment.UserName}@{Environment.MachineName}".ToLowerInvariant());
        bool ok = _dialogs.ShowForm("Generate key", new GenerateKeyView { DataContext = model }, "Generate",
            () => KeyService.ValidateName(model.FileName.Trim(), _session.SshDirectory));
        if (!ok) return;

        var name = model.FileName.Trim();
        if (model.UsePassphrase)
        {
            _keys.GenerateInTerminal(name, model.Type, model.Comment);
            _toast.Show("Enter the passphrase in the terminal window, then press Refresh.", ToastKind.Info, "Refresh",
                () => RefreshCommand.Execute(null), seconds: 15);
        }
        else
        {
            var result = await _keys.GenerateAsync(name, model.Type, model.Comment);
            if (!result.Success) { _dialogs.Info("Key not created", result.Message); return; }
            _toast.Success($"Created ~/.ssh/{name} and {name}.pub.");
        }

        // With a passphrase the file appears once the terminal finishes; the IdentityFile line can be set now.
        if (!string.IsNullOrEmpty(model.AssignToHost)) AssignToHost(model.AssignToHost, "~/.ssh/" + name);

        await RefreshAsync();
    }

    private void AssignToHost(string alias, string keyPath)
    {
        var block = _session.AllBlocks.Select(x => x.Block).FirstOrDefault(b => !b.IsMatch && b.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase));
        if (block is null) return;
        var doc = _session.SourceOf(block).Document;
        block.Set("IdentityFile", keyPath, doc.NewLine);
        block.Set("IdentitiesOnly", "yes", doc.NewLine);
        _session.Commit();
        _toast.Success($"{alias} now uses {keyPath}. Save to write it to the config.");
    }

    // ---------- per-key actions ----------

    [RelayCommand]
    private void CopyPublicKey(KeyItemViewModel? key)
    {
        if (key is null || !key.CanUsePublic) return;
        Clipboard.SetText(File.ReadAllText(key.Info.PublicPath).Trim());
        _toast.Success($"Copied {key.Name}.pub to the clipboard.");
    }

    [RelayCommand]
    private async Task InstallOnServerAsync(KeyItemViewModel? key)
    {
        if (key is null || !key.CanUsePublic) return;
        var hosts = _hosts.Hosts.Where(h => h.CanConnect).Select(h => h.Alias).ToList();
        var model = new ChooseHostModel(hosts, key.UsedBy.FirstOrDefault(hosts.Contains) ?? hosts.FirstOrDefault());
        bool ok = _dialogs.ShowForm($"Install {key.Name} on a server", new ChooseHostView { DataContext = model }, "Open terminal",
            () => string.IsNullOrEmpty(model.Selected) ? "Choose a host." : null);
        if (!ok || model.Selected is null) return;

        var host = _hosts.Hosts.FirstOrDefault(h => h.Alias == model.Selected);
        if (host is not null && !await _hosts.EnsureSavedAsync(host, "install the key")) return;
        _keys.InstallOnServer(key.Info, model.Selected, _session.SshFlagPath);
    }

    [RelayCommand]
    private async Task RebuildPublicAsync(KeyItemViewModel? key)
    {
        if (key is null) return;
        if (await _keys.RebuildPublicAsync(key.Info))
        {
            _toast.Success($"Recreated {key.Name}.pub.");
            await RefreshAsync();
        }
        else
        {
            _toast.Show("This key has a passphrase: enter it in the terminal, then press Refresh.", ToastKind.Info, "Refresh",
                () => RefreshCommand.Execute(null), seconds: 15);
        }
    }

    [RelayCommand]
    private async Task FixPermissionsAsync(KeyItemViewModel? key)
    {
        if (key is null) return;
        if (!_dialogs.Confirm("Fix key permissions",
                $"Remove access for {string.Join(", ", key.Info.PermissionProblems)} so only you can read {key.Name}?\n\n" +
                "This is what Windows OpenSSH requires for private keys.", "Fix permissions")) return;

        try
        {
            KeyPermissions.RestrictToCurrentUser(key.Info.PrivatePath);
            _toast.Success($"Only you can read {key.Name} now.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            _dialogs.Info("Could not change permissions", ex.Message);
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ConvertPuttyAsync(KeyItemViewModel? key)
    {
        if (key is null || !key.IsPutty) return;
        var puttygen = KeyService.FindPuttygen();
        if (puttygen is null)
        {
            _dialogs.Info("PuTTYgen not found",
                "Converting .ppk keys needs puttygen.exe (part of PuTTY). Install PuTTY or put puttygen.exe on your PATH, then try again.\n\n" +
                "Alternatively: open the key in PuTTYgen → Conversions → Export OpenSSH key.");
            return;
        }
        var target = _keys.ConvertPutty(key.Info, puttygen);
        _toast.Show($"Converting to ~/.ssh/{Path.GetFileName(target)} in the terminal. Press Refresh when it finishes.",
            ToastKind.Info, "Refresh", () => RefreshCommand.Execute(null), seconds: 15);
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task DeleteKeyAsync(KeyItemViewModel? key)
    {
        if (key is null) return;
        var used = key.UsedBy.Count == 0 ? "No host uses it." : $"Used by: {string.Join(", ", key.UsedBy)} — they will stop working.";
        if (!_dialogs.Confirm("Delete key",
                $"Move {key.Name}{(key.Info.HasPublic ? " and its .pub" : "")} to the Recycle Bin?\n\n{used}\n\nYou can restore it from the Recycle Bin.",
                "Move to Recycle Bin", danger: true)) return;

        if (RecycleBin.Send([key.Info.PrivatePath, key.Info.PublicPath])) _toast.Success($"{key.Name} moved to the Recycle Bin.");
        else _toast.Error($"Could not delete {key.Name}.");
        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Directory.Exists(_session.SshDirectory))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_session.SshDirectory}\"") { UseShellExecute = true });
    }
}

public sealed partial class GenerateKeyModel(IReadOnlyList<string> hosts, string defaultComment) : ObservableObject
{
    public IReadOnlyList<string> Types { get; } = ["ed25519", "rsa"];
    public IReadOnlyList<string> Hosts { get; } = hosts;

    [ObservableProperty] private string _fileName = "id_ed25519";
    [ObservableProperty] private string _type = "ed25519";
    [ObservableProperty] private string _comment = defaultComment;
    [ObservableProperty] private bool _usePassphrase;
    [ObservableProperty] private string? _assignToHost;

    partial void OnTypeChanged(string value)
    {
        if (FileName is "id_ed25519" or "id_rsa") FileName = value == "rsa" ? "id_rsa" : "id_ed25519";
    }
}

public sealed partial class ChooseHostModel(IReadOnlyList<string> hosts, string? selected) : ObservableObject
{
    public IReadOnlyList<string> Hosts { get; } = hosts;
    [ObservableProperty] private string? _selected = selected;
}
