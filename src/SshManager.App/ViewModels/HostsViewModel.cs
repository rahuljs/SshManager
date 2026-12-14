using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Dialogs;
using SshManager.App.Services;
using SshManager.Core.Config;
using SshManager.Core.Import;
using SshManager.Core.Keys;
using SshManager.Core.Remote;
using SshManager.Core.State;
using SshManager.Core.Tools;

namespace SshManager.App.ViewModels;

public sealed partial class HostsViewModel : ObservableObject
{
    private readonly ToastService _toast;
    private readonly DialogService _dialogs;
    private readonly Action _saveState;

    public HostsViewModel(ConfigSession session, AppState state, Action saveState, ToastService toast, DialogService dialogs)
    {
        Session = session;
        State = state;
        _saveState = saveState;
        _toast = toast;
        _dialogs = dialogs;
        _hostListWidth = new GridLength(Math.Clamp(state.HostListWidth, 220, 700));

        HostsView = CollectionViewSource.GetDefaultView(Hosts);
        HostsView.Filter = o => o is HostItemViewModel h && h.Matches(SearchText);
        HostsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HostItemViewModel.GroupKey)));
        HostsView.SortDescriptions.Add(new SortDescription(nameof(HostItemViewModel.GroupOrder), ListSortDirection.Ascending));
        HostsView.SortDescriptions.Add(new SortDescription(nameof(HostItemViewModel.GroupKey), ListSortDirection.Ascending));
        HostsView.SortDescriptions.Add(new SortDescription(nameof(HostItemViewModel.FavoriteOrder), ListSortDirection.Ascending));
        HostsView.SortDescriptions.Add(new SortDescription(nameof(HostItemViewModel.Order), ListSortDirection.Ascending));
        if (HostsView is ICollectionViewLiveShaping live)
        {
            live.IsLiveGrouping = true;
            live.IsLiveSorting = true;
            foreach (var p in new[] { nameof(HostItemViewModel.GroupKey), nameof(HostItemViewModel.GroupOrder), nameof(HostItemViewModel.FavoriteOrder) })
            {
                live.LiveGroupingProperties.Add(p);
                live.LiveSortingProperties.Add(p);
            }
        }

        session.Reloaded += (_, _) => Rebuild();
        session.Changed += (_, _) => OnSessionChanged();
    }

    public ConfigSession Session { get; }
    public AppState State { get; }

    public ObservableCollection<HostItemViewModel> Hosts { get; } = new();
    public ICollectionView HostsView { get; }
    public ObservableCollection<HostItemViewModel> RecentHosts { get; } = new();
    public ObservableCollection<string> KeyFiles { get; } = new();
    public ObservableCollection<string> Groups { get; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private HostItemViewModel? _selectedHost;
    [ObservableProperty] private HostEditorViewModel? _editor;
    [ObservableProperty] private string _rawText = "";
    [ObservableProperty] private string _effectiveConfig = "";
    [ObservableProperty] private bool _noResults;
    [ObservableProperty] private bool _selectedIsModified;
    [ObservableProperty] private GridLength _hostListWidth;

    public bool IsConfigEmpty => Hosts.Count == 0;
    public bool HasRecent => RecentHosts.Count > 0;

    /// <summary>Raised for Ctrl+F so the view can focus its search box.</summary>
    public event EventHandler? FocusSearchRequested;
    public void RequestSearchFocus() => FocusSearchRequested?.Invoke(this, EventArgs.Empty);

    partial void OnHostListWidthChanged(GridLength value)
    {
        if (value.IsAbsolute) State.HostListWidth = value.Value;
    }

    partial void OnSearchTextChanged(string value)
    {
        HostsView.Refresh();
        UpdateNoResults();
    }

    partial void OnSelectedHostChanged(HostItemViewModel? value)
    {
        Editor = value is null ? null : CreateEditor(value.Block);
        RawText = value is null ? "" : SourceDoc(value.Block).BlockToText(value.Block, "\r\n");
        EffectiveConfig = "";
        SelectedIsModified = value is not null && value.IsModified && Session.HasSavedVersion(value.Block);
        if (value is not null && !value.Block.IsWildcard) State.LastSelectedHost = value.Alias;
        NotifyCommands();
    }

    private HostEditorViewModel CreateEditor(ConfigBlock block)
        => new(block, SourceDoc(block).NewLine, new EditorContext(
            Session.SshDirectory,
            (alias, except) => Session.AliasTaken(alias, except),
            alias => Session.AliasTaken(alias, null),
            () => Session.Commit(),
            (oldAlias, newAlias) => { State.RenameAlias(oldAlias, newAlias); _saveState(); try { CredentialStore.Rename(oldAlias, newAlias); } catch (Exception) { /* keep the old entry */ } }));

    private SshConfigDocument SourceDoc(ConfigBlock block) => Session.SourceOf(block).Document;

    // ---------- list maintenance ----------

    /// <summary>Recreates every row from the documents (after load, undo, redo or structural edits).</summary>
    public void Rebuild(ConfigBlock? select = null)
    {
        var selectedTitle = SelectedHost?.Title;
        Hosts.Clear();
        int order = 0;
        foreach (var (_, block) in Session.AllBlocks) Hosts.Add(new HostItemViewModel(block, order++, this));

        ReloadKeys();
        RefreshGroups();
        RefreshRecent();
        OnPropertyChanged(nameof(IsConfigEmpty));

        SelectedHost = (select is null ? null : Hosts.FirstOrDefault(h => h.Block == select))
                       ?? Hosts.FirstOrDefault(h => h.Title == selectedTitle)
                       ?? Hosts.FirstOrDefault(h => h.Alias.Equals(State.LastSelectedHost, StringComparison.OrdinalIgnoreCase))
                       ?? Hosts.FirstOrDefault(h => !h.Block.IsWildcard)
                       ?? Hosts.FirstOrDefault();
        UpdateNoResults();
    }

    private void OnSessionChanged()
    {
        // After a structural edit (delete, raw apply…) some rows point at removed blocks;
        // the caller rebuilds the list right after, so skip the refresh until then.
        if (Hosts.Any(h => Session.TrySourceOf(h.Block) is null)) return;

        foreach (var h in Hosts) h.Refresh();
        if (SelectedHost is not null)
        {
            RawText = SourceDoc(SelectedHost.Block).BlockToText(SelectedHost.Block, "\r\n");
            SelectedIsModified = SelectedHost.IsModified && Session.HasSavedVersion(SelectedHost.Block);
        }
        RefreshGroups();
        RefreshRecent();
    }

    public void ReloadKeys()
    {
        KeyFiles.Clear();
        foreach (var key in KeyLocator.ListPrivateKeys(Session.SshDirectory)) KeyFiles.Add(key);
    }

    private void RefreshGroups()
    {
        var groups = Hosts.Select(h => h.Block.Group).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g).ToList();
        if (groups.SequenceEqual(Groups)) return;
        Groups.Clear();
        foreach (var g in groups) Groups.Add(g);
    }

    private void RefreshRecent()
    {
        RecentHosts.Clear();
        foreach (var r in State.Recent)
        {
            var item = Hosts.FirstOrDefault(h => h.CanConnect && h.Alias.Equals(r.Alias, StringComparison.OrdinalIgnoreCase));
            if (item is not null && RecentHosts.Count < 6) RecentHosts.Add(item);
        }
        OnPropertyChanged(nameof(HasRecent));
    }

    private void UpdateNoResults() => NoResults = Hosts.Count > 0 && !HostsView.Cast<object>().Any();

    private HostItemViewModel? Target(HostItemViewModel? item) => item ?? SelectedHost;

    private void NotifyCommands()
    {
        DuplicateHostCommand.NotifyCanExecuteChanged();
        DeleteHostCommand.NotifyCanExecuteChanged();
        ConnectCommand.NotifyCanExecuteChanged();
        TestCommand.NotifyCanExecuteChanged();
        FetchSystemInfoCommand.NotifyCanExecuteChanged();
        ResolveEffectiveCommand.NotifyCanExecuteChanged();
        ApplyRawCommand.NotifyCanExecuteChanged();
        DiscardHostChangesCommand.NotifyCanExecuteChanged();
        SavePasswordCommand.NotifyCanExecuteChanged();
        ForgetPasswordCommand.NotifyCanExecuteChanged();
        SetUpKeyLoginCommand.NotifyCanExecuteChanged();
        CreateShellEntryCommand.NotifyCanExecuteChanged();
    }

    // ---------- CRUD ----------

    [RelayCommand]
    private async Task NewHostAsync()
    {
        var model = new NewHostModel(KeyFiles.ToList(), Groups.ToList()) { Group = SelectedHost?.Block.Group ?? "" };
        bool ok = _dialogs.ShowForm("New host", new NewHostView { DataContext = model }, "Add host",
            () => model.Validate(a => Session.AliasTaken(a, null)));
        if (!ok) return;

        var doc = Session.Main.Document;
        var block = doc.AddHost(model.Alias.Trim(), string.IsNullOrWhiteSpace(model.Group) ? null : model.Group);
        block.Set("HostName", model.HostName, doc.NewLine);
        block.Set("User", model.User, doc.NewLine);
        block.Set("Port", model.Port, doc.NewLine);
        block.Set("IdentityFile", model.IdentityFile, doc.NewLine);
        Session.Commit();
        SearchText = "";
        Rebuild(block);
        _toast.Success($"Added {block.Alias}. Save to write it to the config.");

        if (model.TestAfterAdding && SelectedHost is { } item) await TestAsync(item);
    }

    private bool CanEditStructure(HostItemViewModel? item) => Target(item) is not null;
    private bool CanDuplicate(HostItemViewModel? item) => Target(item) is { Block.IsMatch: false };

    [RelayCommand(CanExecute = nameof(CanDuplicate))]
    private void DuplicateHost(HostItemViewModel? item)
    {
        var source = Target(item)!.Block;
        var alias = UniqueAlias(source.Alias + "-copy");
        var copy = SourceDoc(source).Duplicate(source, alias);
        Session.Commit();
        Rebuild(copy);
        _toast.Success($"Duplicated as {alias}.");
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void DeleteHost(HostItemViewModel? item)
    {
        var target = Target(item)!;
        int index = Hosts.IndexOf(target);
        SourceDoc(target.Block).Remove(target.Block);
        Session.Commit();
        int historyPoint = Session.HistoryIndex;

        Rebuild();
        if (Hosts.Count > 0) SelectedHost = Hosts[Math.Clamp(index, 0, Hosts.Count - 1)];

        _toast.Show($"Deleted {target.Title}. Not saved yet.", ToastKind.Info, "Undo", () =>
        {
            if (Session.HistoryIndex == historyPoint) Session.Undo();
            else _toast.Warning("Other edits were made since; use Ctrl+Z to step back.");
        }, seconds: 8);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ApplyRaw()
    {
        var item = SelectedHost!;
        try
        {
            var block = SourceDoc(item.Block).ReplaceBlock(item.Block, RawText);
            Session.Commit();
            Rebuild(block);
            _toast.Success("Raw text applied.");
        }
        catch (FormatException ex)
        {
            _dialogs.Info("Cannot apply", ex.Message);
        }
    }

    private bool HasSelection() => SelectedHost is not null;
    private bool HasEditableSelection() => SelectedHost is { Block.IsMatch: false };

    private bool CanDiscard() => SelectedHost is not null && SelectedIsModified;

    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private void DiscardHostChanges()
    {
        var restored = Session.DiscardBlock(SelectedHost!.Block);
        if (restored is null)
        {
            _toast.Warning("This host is new or renamed since the last save; use Undo or Delete instead.");
            return;
        }
        Rebuild(restored);
        _toast.Success("Changes to this host discarded.");
    }

    partial void OnSelectedIsModifiedChanged(bool value) => DiscardHostChangesCommand.NotifyCanExecuteChanged();

    private string UniqueAlias(string baseAlias)
    {
        var alias = baseAlias;
        for (int n = 2; Session.AliasTaken(alias, null); n++) alias = $"{baseAlias}-{n}";
        return alias;
    }

    // ---------- ssh actions ----------

    private bool CanUseSsh(HostItemViewModel? item) => Target(item) is { CanConnect: true };

    /// <summary>Set by the shell: runs the normal Save (review dialog, conflict check).</summary>
    internal Func<Task>? SaveConfig { get; set; }

    /// <summary>
    /// Terminals run ssh against the saved config file. If this host is new or edited and not saved yet,
    /// offer to save first (a new host would otherwise fail with "Could not resolve hostname").
    /// Returns false when the user cancels or the save did not happen.
    /// </summary>
    internal async Task<bool> EnsureSavedAsync(HostItemViewModel host, string action)
    {
        if (Session.TrySourceOf(host.Block) is null) return true;
        bool isNew = !Session.HasSavedVersion(host.Block);
        if (!isNew && !Session.IsBlockModified(host.Block)) return true;

        if (isNew)
        {
            if (!_dialogs.Confirm("Save first",
                    $"{host.Alias} isn't saved to your ssh config yet, so ssh can't find it.\n\nSave the config now and {action}?",
                    "Save and continue")) return false;
        }
        else
        {
            var choice = _dialogs.Ask("Unsaved changes",
                $"{host.Alias} has changes that aren't saved. ssh uses the saved config file.\n\nSave now and {action} with your changes?",
                "Save and continue", "Use saved version");
            if (choice == DialogChoice.Secondary) return true;
            if (choice != DialogChoice.Primary) return false;
        }

        if (SaveConfig is null) { _toast.Warning("Save your changes (Ctrl+S), then try again."); return false; }
        await SaveConfig();
        if (!Session.HasSavedVersion(host.Block) || Session.IsBlockModified(host.Block))
        {
            _toast.Warning("Not saved, so nothing was opened.");
            return false;
        }
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private async Task ConnectAsync(HostItemViewModel? item)
    {
        var target = Target(item)!;
        if (!await EnsureSavedAsync(target, "connect")) return;
        // A host with its own RemoteCommand (e.g. a terminal entry) already decides where it opens.
        var startCommand = target.Block.Get("RemoteCommand") is { Length: > 0 } rc && !rc.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? null
            : CommandScript.ConnectCommand(target.StartFolder, target.DeviceType == DeviceType.Windows);
        Session.Cli.OpenInTerminal(target.Alias, Session.SshFlagPath, startCommand);
        State.AddRecent(target.Alias);
        _saveState();
        RefreshRecent();
    }

    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private async Task TestAsync(HostItemViewModel? item)
    {
        var target = Target(item)!;
        var alias = target.Alias;
        target.SetTesting();
        string? preview = null;
        try
        {
            preview = await Session.WritePreviewAsync();
            var result = await Session.Cli.TestConnectionAsync(alias, preview);
            bool usedPassword = Session.Cli.UsesSavedPassword(alias);
            var message = RemoteShell.LoginProblem(result.StdErr, usedPassword) ?? FirstLine(result.Message);
            State.LastTests[alias] = new TestRecord(result.Success, DateTime.Now, result.Success ? "" : message);
            _saveState();

            if (result.Success) _toast.Success(usedPassword ? $"{alias}: connected and logged in with the saved password." : $"{alias}: connected and logged in with your key.");
            else _toast.Error($"{alias}: {message}");
        }
        catch (Exception ex)
        {
            _toast.Error($"{alias}: {ex.Message}");
        }
        finally
        {
            DeleteQuietly(preview);
            target.LoadStatus();
        }
    }

    public IReadOnlyList<DeviceType> DeviceTypes { get; } = Enum.GetValues<DeviceType>();

    public void SaveState() => _saveState();

    /// <summary>Runs a probe script on a host via the current (unsaved-included) config and learns its device type.</summary>
    internal async Task<RemoteRun> RunRemoteAsync(HostItemViewModel host, string linuxScript, string windowsScript, TimeSpan timeout)
    {
        if (!host.CanConnect) return new RemoteRun("", DeviceType.Any, "This is a pattern (defaults for other hosts), not a server — pick a real host.");
        string? preview = null;
        try
        {
            preview = await Session.WritePreviewAsync();
            var run = await RemoteShell.RunAsync(Session.Cli, host.Alias, preview, host.DeviceType, linuxScript, windowsScript, timeout);
            if (run.Ok) LearnDeviceType(host, run.Detected);
            return run;
        }
        catch (Exception ex)
        {
            return new RemoteRun("", DeviceType.Any, ex.Message);
        }
        finally
        {
            DeleteQuietly(preview);
        }
    }

    // ---------- password hosts: saved password (opt-in) or one-click key login ----------

    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private void SavePassword(HostItemViewModel? item)
    {
        var target = Target(item)!;
        bool replacing = target.HasSavedPassword;
        var view = new PasswordView(target.Alias, target.Block.Get("User"), target.Block.Get("HostName"), replacing);
        try
        {
            if (!_dialogs.ShowForm(replacing ? "Change saved password" : "Save password", view, "Save",
                    () => view.Password.Length == 0 ? "Enter the password." : null)) return;
            CredentialStore.Save(target.Alias, view.Password);
        }
        catch (Exception ex)
        {
            _toast.Error("Could not save the password: " + ex.Message);
            return;
        }
        finally
        {
            view.Clear();
        }
        target.RefreshLogin();
        _toast.Show($"{target.Alias}: password saved. Press Test to check it.", ToastKind.Success, "Test",
            () => TestCommand.Execute(target), seconds: 12);
    }

    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private void ForgetPassword(HostItemViewModel? item)
    {
        var target = Target(item)!;
        if (!target.HasSavedPassword) return;
        if (!_dialogs.Confirm("Forget password", $"Remove the saved password for {target.Alias} from Windows Credential Manager?\n\n" +
                "Connect will ask for it in the terminal again, and the checks will need key login.", "Forget", danger: true)) return;
        CredentialStore.Delete(target.Alias);
        target.RefreshLogin();
        _toast.Success($"{target.Alias}: saved password removed.");
    }

    /// <summary>
    /// ssh-copy-id in one click: picks (or creates) a key, then opens a terminal where the server password is typed
    /// once (or the saved one is used) to add the public key to ~/.ssh/authorized_keys. No config change is needed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private async Task SetUpKeyLoginAsync(HostItemViewModel? item)
    {
        var target = Target(item)!;
        if (!await EnsureSavedAsync(target, "set up key login")) return;

        var choice = KeyLoginSetup.Choose(target.Block.Get("IdentityFile"), Session.SshDirectory, File.Exists);
        if (choice.Problem is not null) { _dialogs.Info("Can't set up key login", choice.Problem); return; }

        var keyText = choice.Name is null ? choice.PrivatePath : "~/.ssh/" + choice.Name;
        var steps = (choice.Generate ? $"1. Create a new key {keyText} (ed25519, no passphrase) on this PC.\n" : $"1. Use your key {keyText}.\n") +
                    "2. Open a terminal that connects to the server. " +
                    (target.HasSavedPassword ? "Your saved password is used.\n" : "Type the server password there — once.\n") +
                    "3. Add the public key to ~/.ssh/authorized_keys on the server (only if it isn't there yet).\n\n" +
                    "After that, Test and every tab log in with the key; no password needed.";
        if (!_dialogs.Confirm($"Set up key login for {target.Alias}", steps, "Continue")) return;

        var keys = new KeyService(Session.Cli, Session.SshDirectory);
        if (choice.Generate)
        {
            var created = await keys.GenerateAsync(choice.Name!, "ed25519", $"{Environment.UserName}@{Environment.MachineName}".ToLowerInvariant());
            if (!created.Success) { _dialogs.Info("Key not created", created.Message); return; }
        }
        var info = await keys.InspectAsync(choice.PrivatePath);
        if (choice.RebuildPublic && !await keys.RebuildPublicAsync(info))
        {
            _toast.Warning("The key has a passphrase: enter it in the terminal to rebuild its .pub file, then press Set up key login again.");
            return;
        }

        keys.InstallOnServer(info, target.Alias, Session.SshFlagPath);
        _toast.Show($"When the terminal says \"Key installed\", press Test — {target.Alias} should log in with {keyText}.",
            ToastKind.Info, "Test", () => TestCommand.Execute(target), seconds: 30);
    }

    /// <summary>
    /// New hosts that log in like <paramref name="source"/> (same address, port, key, jump host) and open in a site's folder.
    /// Optionally log in as the folder's owner. Not saved: the user reviews and saves as usual.
    /// </summary>
    internal IReadOnlyList<string> CreateConnectionsFromSites(HostItemViewModel source, IEnumerable<SiteEntry> sites, bool loginAsOwner)
    {
        var created = new List<string>();
        ConfigBlock? last = null;
        var doc = SourceDoc(source.Block);
        foreach (var site in sites)
        {
            var alias = UniqueAlias(SitesProbe.AliasFor(site.Name));
            var copy = doc.Duplicate(source.Block, alias);
            bool asOwner = loginAsOwner && site.Owner.Length > 0 && site.Owner != "root";
            if (asOwner) copy.Set("User", site.Owner, doc.NewLine);
            // Same server, same user: the password saved for the source host (opt-in) is the same password.
            else CopySavedPassword(source.Alias, alias);
            State.StartFolders[alias] = site.Folder;
            State.SitesFor(alias).Add(new SiteEntry { Name = site.Name, Folder = site.Folder, Kinds = site.Kinds.ToList(), Source = site.Source, Owner = site.Owner, Aliases = site.Aliases.ToList() });
            State.SetDeviceType(alias, source.DeviceType);
            created.Add(alias);
            last = copy;
        }
        if (last is null) return created;
        Session.Commit();
        _saveState();
        Rebuild(last);
        return created;
    }

    private static void CopySavedPassword(string fromAlias, string toAlias)
    {
        try
        {
            if (CredentialStore.Read(fromAlias) is { } password) CredentialStore.Save(toAlias, password);
        }
        catch (Exception) { /* the new host can still use Save password itself */ }
    }

    /// <summary>
    /// Asks (same user, or the folder's owner) and creates one connection for <paramref name="site"/>. Returns the new alias, or null.
    /// </summary>
    internal string? CopySiteAsConnection(HostItemViewModel source, SiteEntry site)
    {
        var user = source.Block.Get("User") ?? "";
        bool ownerOption = site.Owner.Length > 0 && site.Owner != "root" && !site.Owner.Equals(user, StringComparison.Ordinal);
        var alias = UniqueAlias(SitesProbe.AliasFor(site.Name));
        var message = $"Create a new connection \"{alias}\" that logs in like {source.Alias}" + (user.Length > 0 ? $" (as {user})" : "") +
                      $" and opens in\n{site.Folder}." +
                      (ownerOption ? $"\n\nOr log in as the folder's owner, {site.Owner}. That user needs its own key or password (use Set up key login on the new host)." : "") +
                      "\n\nNothing is saved until you press Save.";
        bool asOwner;
        if (ownerOption)
        {
            var choice = _dialogs.Ask("New connection", message, $"Create (as {(user.Length > 0 ? user : "same user")})", $"Create as {site.Owner}");
            if (choice == DialogChoice.Primary) asOwner = false;
            else if (choice == DialogChoice.Secondary) asOwner = true;
            else return null;
        }
        else
        {
            if (!_dialogs.Confirm("New connection", message, "Create")) return null;
            asOwner = false;
        }
        var created = CreateConnectionsFromSites(source, [site], asOwner);
        if (created.Count == 0) return null;
        _toast.Show($"Created {created[0]}. Press Save to write it to the ssh config.", ToastKind.Success, "Save now", () => SaveConfig?.Invoke(), seconds: 10);
        return created[0];
    }

    /// <summary>A login shell in <paramref name="folder"/> on <paramref name="host"/>, in a terminal window.</summary>
    internal async Task OpenShellInAsync(HostItemViewModel host, string folder)
    {
        if (!host.CanConnect) return;
        try
        {
            if (!await EnsureSavedAsync(host, "open the terminal")) return;
            // Same as Connect, but in this folder (the user's normal login shell; a missing folder stays home with a note).
            Session.Cli.OpenInTerminal(host.Alias, Session.SshFlagPath, CommandScript.ConnectCommand(folder, host.DeviceType == DeviceType.Windows));
            State.AddRecent(host.Alias);
            _saveState();
            RefreshRecent();
        }
        catch (Exception ex)
        {
            _toast.Error(ex.Message);
        }
    }

    /// <summary>
    /// Writes a second host to the ssh config that opens a shell in the start folder (RemoteCommand + RequestTTY),
    /// so `ssh name` in any terminal lands there. The original host stays untouched for scp/sftp/git and the app's checks.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private void CreateShellEntry(HostItemViewModel? item)
    {
        var target = Target(item)!;
        var folder = target.StartFolder.Trim();
        if (folder.Length == 0 || folder == "~")
        {
            _dialogs.Info("Set a start folder first", "Type the folder in Start folder (or pin a site on the Commands tab), then try again.");
            return;
        }
        if (target.DeviceType == DeviceType.Windows)
        {
            _dialogs.Info("Linux servers only", "Terminal entries use a Linux shell command. For Windows servers use Connect in SSH Manager, which opens in the start folder.");
            return;
        }

        var name = UniqueAlias(CommandScript.ShellEntryAlias(target.Alias, folder));
        var remote = CommandScript.ShellEntryCommand(folder);
        var preview = $"Host {name}\n    (same HostName, User, Port and key as {target.Alias})\n    RequestTTY yes\n    RemoteCommand {remote}";
        if (!_dialogs.Confirm("Add terminal entry to ssh config",
                $"This adds a new host to your ssh config:\n\n{preview}\n\n" +
                $"Then `ssh {name}` in any terminal (Windows Terminal, PowerShell, VS Code's terminal) opens a shell in {folder}.\n\n" +
                $"Keep using {target.Alias} for scp, sftp, WinSCP, git, VS Code Remote and SSH Manager's tabs: an entry with RemoteCommand can only open a shell.\n\n" +
                "It is written when you press Save.", "Add")) return;

        var doc = SourceDoc(target.Block);
        var copy = doc.Duplicate(target.Block, name);
        copy.Set("RequestTTY", "yes", doc.NewLine);
        copy.Set("RemoteCommand", remote, doc.NewLine);
        State.SetDeviceType(name, target.DeviceType);
        Session.Commit();
        _saveState();
        Rebuild(copy);
        _toast.Show($"Added {name}. Press Save to write it to the ssh config, then run: ssh {name}", ToastKind.Success, seconds: 15);
    }

    internal DialogService Dialogs => _dialogs;
    internal ToastService Toast => _toast;

    /// <summary>Runs a changing command on a host in a visible terminal (sudo password and confirmations happen there).</summary>
    internal void RunOnServer(HostItemViewModel host, string title, string command, string banner) => _ = RunOnServerAsync(host, title, command, banner);

    private async Task RunOnServerAsync(HostItemViewModel host, string title, string command, string banner)
    {
        try
        {
            if (!await EnsureSavedAsync(host, "open the terminal")) return;
            Session.Cli.RunRemoteInTerminal($"{title} — {host.Alias}", host.Alias, Session.SshFlagPath, command, banner);
            _toast.Show("Opened a terminal — follow it there, then press Refresh here.", ToastKind.Info);
        }
        catch (Exception ex)
        {
            _toast.Error(ex.Message);
        }
    }

    /// <summary>The real hostname ssh connects to (after HostName/Match rules), and whether a jump host is used.</summary>
    internal async Task<(string? Host, bool ViaProxy)> ResolveTargetAsync(HostItemViewModel host)
    {
        string? preview = null;
        try
        {
            preview = await Session.WritePreviewAsync();
            var result = await Session.Cli.EffectiveConfigAsync(host.Alias, preview);
            if (!result.Success) return (null, false);
            string? name = null;
            bool proxy = false;
            foreach (var line in result.StdOut.Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("hostname ")) name = t[9..].Trim();
                if (t.StartsWith("proxyjump ") || t.StartsWith("proxycommand ")) proxy = true;
            }
            return (name, proxy);
        }
        finally
        {
            DeleteQuietly(preview);
        }
    }

    private void LearnDeviceType(HostItemViewModel host, DeviceType detected)
    {
        // "Any" learns the real type the first time it is detected.
        if (host.DeviceType != DeviceType.Any || detected == DeviceType.Any) return;
        host.DeviceType = detected;
        _toast.Success($"{host.Alias}: detected {detected}; device type saved.");
    }

    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private async Task FetchSystemInfoAsync(HostItemViewModel? item)
    {
        var target = Target(item)!;
        if (target.IsFetchingSystem) return;
        target.IsFetchingSystem = true;
        target.SystemError = null;
        string? preview = null;
        try
        {
            preview = await Session.WritePreviewAsync();
            var result = await SystemProbe.FetchAsync(Session.Cli, target.Alias, preview, target.DeviceType);
            if (result.Info is { } info)
            {
                target.SystemInfo = info;
                LearnDeviceType(target, info.DeviceType);
            }
            else
            {
                target.SystemError = result.Error;
            }
        }
        catch (Exception ex)
        {
            target.SystemError = ex.Message;
        }
        finally
        {
            DeleteQuietly(preview);
            target.IsFetchingSystem = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private async Task ResolveEffectiveAsync()
    {
        string? preview = null;
        try
        {
            preview = await Session.WritePreviewAsync();
            var result = await Session.Cli.EffectiveConfigAsync(SelectedHost!.Alias, preview);
            EffectiveConfig = result.Success ? result.StdOut : "ssh -G failed:\n" + result.Message;
        }
        finally
        {
            DeleteQuietly(preview);
        }
    }

    [RelayCommand]
    private void CopySshCommand(HostItemViewModel? item)
    {
        var target = Target(item);
        if (target is null) return;
        var flag = Session.SshFlagPath is null ? "" : $"-F \"{Session.SshFlagPath}\" ";
        Clipboard.SetText($"ssh {flag}{target.Alias}");
        _toast.Success("Copied: ssh " + target.Alias);
    }

    [RelayCommand]
    private void CopyHostName(HostItemViewModel? item)
    {
        var target = Target(item);
        if (target is null) return;
        var host = target.Block.Get("HostName") ?? target.Alias;
        Clipboard.SetText(host);
        _toast.Success("Copied: " + host);
    }

    [RelayCommand]
    private void ToggleFavorite(HostItemViewModel? item)
    {
        var target = Target(item);
        if (target is null || target.Block.IsWildcard) return;
        State.ToggleFavorite(target.Alias);
        _saveState();
        target.Refresh();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void ImportPutty()
    {
        var sessions = PuttyRegistry.ReadSessions();
        if (sessions.Count == 0)
        {
            _toast.Show("No PuTTY SSH sessions found on this PC.");
            return;
        }

        var items = sessions.Select(s =>
        {
            var alias = PuttyImporter.SuggestAlias(s.SessionName);
            var taken = Session.AliasTaken(alias, null);
            var key = PuttyImporter.ResolveKey(s, Session.SshDirectory);
            var note = taken ? "An existing host already uses this alias — rename to import." :
                       s.UsesPuttyKey && key is null ? "Uses a .ppk key: convert it on the Keys page, then set the key." :
                       key is not null ? "Key: " + key : null;
            return new PuttyImportItem(s, alias, key, note) { IsSelected = !taken };
        }).ToList();

        bool ok = _dialogs.ShowForm("Import from PuTTY", new PuttyImportView { DataContext = items }, "Import selected", () =>
        {
            var chosen = items.Where(i => i.IsSelected).ToList();
            if (chosen.Count == 0) return "Select at least one session.";
            var dup = chosen.GroupBy(i => i.Alias.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dup is not null) return $"Alias \"{dup.Key}\" is used twice.";
            foreach (var i in chosen)
                if (HostValidator.ValidatePatterns(i.Alias, a => Session.AliasTaken(a, null)) is { } error) return $"{i.Alias}: {error}";
            return null;
        });
        if (!ok) return;

        var doc = Session.Main.Document;
        ConfigBlock? last = null;
        foreach (var item in items.Where(i => i.IsSelected))
            last = PuttyImporter.AddToDocument(doc, item.Session, item.Alias.Trim(), item.Key);
        Session.Commit();
        Rebuild(last);
        _toast.Success($"Imported {items.Count(i => i.IsSelected)} PuTTY session(s). Save to write them to the config.");
    }

    private static string FirstLine(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "failed";

    private static void DeleteQuietly(string? path)
    {
        try { if (path is not null && File.Exists(path)) File.Delete(path); } catch (IOException) { }
    }
}
