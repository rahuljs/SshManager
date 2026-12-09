using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.Core.Config;
using SshManager.Core.Keys;
using SshManager.Core.Tools;

namespace SshManager.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConfigFileService _file;
    private readonly OpenSshCli _cli = new();
    private readonly BackupService _backups = new();
    private readonly FileSystemWatcher? _watcher;
    private SshConfigDocument _doc = SshConfigDocument.Parse("");

    public MainViewModel(string? configPath)
    {
        _file = new ConfigFileService(configPath);

        HostsView = CollectionViewSource.GetDefaultView(Hosts);
        HostsView.Filter = o => o is HostItemViewModel h && h.Matches(SearchText);
        HostsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HostItemViewModel.Group)));
        if (HostsView is ICollectionViewLiveShaping live)
        {
            live.IsLiveGrouping = true;
            live.LiveGroupingProperties.Add(nameof(HostItemViewModel.Group));
        }

        Load();

        if (Directory.Exists(_file.Directory))
        {
            _watcher = new FileSystemWatcher(_file.Directory, Path.GetFileName(_file.ConfigPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += OnConfigFileEvent;
            _watcher.Created += OnConfigFileEvent;
            _watcher.Deleted += OnConfigFileEvent;
            _watcher.Renamed += OnConfigFileEvent;
        }
    }

    public ObservableCollection<HostItemViewModel> Hosts { get; } = new();
    public ICollectionView HostsView { get; }
    public ObservableCollection<string> KeyFiles { get; } = new();

    public string ConfigPath => _file.ConfigPath;
    public string WindowTitle => $"SSH Manager — {ConfigPath}{(IsDirty ? " •" : "")}";
    public string HostCountText => $"{Hosts.Count(h => !h.Block.IsWildcard)} hosts";
    public IReadOnlyList<string> Includes => _doc.Includes.ToList();
    public bool HasIncludes => Includes.Count > 0;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private HostItemViewModel? _selectedHost;
    [ObservableProperty] private HostEditorViewModel? _editor;
    [ObservableProperty] private string _rawText = "";
    [ObservableProperty] private string _effectiveConfig = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _externalChange;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private bool _isDirty;

    partial void OnSearchTextChanged(string value) => HostsView.Refresh();

    partial void OnSelectedHostChanged(HostItemViewModel? value)
    {
        Editor = value is null ? null : new HostEditorViewModel(value.Block, _doc.NewLine, OnEditorChanged);
        RawText = value is null ? "" : _doc.BlockToText(value.Block, "\r\n");
        EffectiveConfig = "";
        DuplicateHostCommand.NotifyCanExecuteChanged();
        DeleteHostCommand.NotifyCanExecuteChanged();
        ConnectCommand.NotifyCanExecuteChanged();
        TestCommand.NotifyCanExecuteChanged();
        ResolveEffectiveCommand.NotifyCanExecuteChanged();
        ApplyRawCommand.NotifyCanExecuteChanged();
    }

    private void OnEditorChanged()
    {
        IsDirty = true;
        SelectedHost?.Refresh();
        if (SelectedHost is not null) RawText = _doc.BlockToText(SelectedHost.Block, "\r\n");
        OnPropertyChanged(nameof(HostCountText));
    }

    // ---------- load / save ----------

    private void Load()
    {
        var selectedAlias = SelectedHost?.Block.Patterns;
        _doc = _file.Load();

        Hosts.Clear();
        foreach (var block in _doc.Blocks) Hosts.Add(new HostItemViewModel(block));

        KeyFiles.Clear();
        foreach (var key in KeyLocator.ListPrivateKeys(ConfigFileService.SshDirectory)) KeyFiles.Add(key);

        IsDirty = false;
        ExternalChange = false;
        SelectedHost = Hosts.FirstOrDefault(h => h.Block.Patterns == selectedAlias)
                       ?? Hosts.FirstOrDefault(h => !h.Block.IsWildcard)
                       ?? Hosts.FirstOrDefault();
        OnPropertyChanged(nameof(HostCountText));
        OnPropertyChanged(nameof(Includes));
        OnPropertyChanged(nameof(HasIncludes));
        Status = File.Exists(ConfigPath) ? $"Loaded {Path.GetFileName(ConfigPath)}." : "No config file yet; it will be created on save.";
    }

    [RelayCommand]
    private void Reload()
    {
        if (IsDirty && !Confirm("Discard unsaved changes and reload from disk?")) return;
        Load();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        IsBusy = true;
        try
        {
            SaveResult result;
            try
            {
                result = await _file.SaveAsync(_doc, _cli, _backups);
            }
            catch (ConfigChangedOnDiskException ex)
            {
                if (!Confirm(ex.Message + "\n\nOverwrite it with your version? (A backup is made first.)")) return;
                result = await _file.SaveAsync(_doc, _cli, _backups, force: true);
            }

            if (!result.Success)
            {
                MessageBox.Show(result.Error, "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
                Status = "Not saved: ssh reported an error.";
                return;
            }

            IsDirty = false;
            ExternalChange = false;
            Status = result.BackupPath is null ? "Saved." : $"Saved. Backup: {Path.GetFileName(result.BackupPath)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnConfigFileEvent(object sender, FileSystemEventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_file.ChangedOnDisk()) return; // our own save
            if (IsDirty) ExternalChange = true;
            else Load();
        });
    }

    // ---------- host CRUD ----------

    [RelayCommand]
    private void NewHost()
    {
        var alias = UniqueAlias("new-host");
        var block = _doc.AddHost(alias, SelectedHost?.Block.Group);
        block.Set("HostName", "example.com", _doc.NewLine);
        AddAndSelect(block);
        Status = $"Added {alias}. Rename it in the Host field.";
    }

    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private void DuplicateHost()
    {
        var source = SelectedHost!.Block;
        var alias = UniqueAlias(source.Alias + "-copy");
        AddAndSelect(_doc.Duplicate(source, alias));
        Status = $"Duplicated as {alias}.";
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void DeleteHost()
    {
        var item = SelectedHost!;
        if (!Confirm($"Delete \"{item.Title}\"?\n\nThis takes effect when you save; a backup of the file is made first.")) return;

        int index = Hosts.IndexOf(item);
        _doc.Remove(item.Block);
        Hosts.Remove(item);
        IsDirty = true;
        SelectedHost = Hosts.Count == 0 ? null : Hosts[Math.Min(index, Hosts.Count - 1)];
        OnPropertyChanged(nameof(HostCountText));
        Status = $"Deleted {item.Title} (not saved yet).";
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ApplyRaw()
    {
        var item = SelectedHost!;
        try
        {
            var block = _doc.ReplaceBlock(item.Block, RawText);
            item.Replace(block);
            IsDirty = true;
            OnSelectedHostChanged(item);
            HostsView.Refresh();
            Status = "Raw text applied.";
        }
        catch (FormatException ex)
        {
            MessageBox.Show(ex.Message, "Cannot apply", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AddAndSelect(ConfigBlock block)
    {
        var item = new HostItemViewModel(block);
        Hosts.Insert(_doc.Blocks.IndexOf(block), item);
        IsDirty = true;
        SearchText = "";
        SelectedHost = item;
        OnPropertyChanged(nameof(HostCountText));
    }

    private string UniqueAlias(string baseAlias)
    {
        var alias = baseAlias;
        for (int n = 2; _doc.FindHost(alias) is not null; n++) alias = $"{baseAlias}-{n}";
        return alias;
    }

    // ---------- ssh actions ----------

    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private void Connect()
    {
        if (IsDirty) Status = "Note: Connect uses the saved file; save first to use your edits.";
        _cli.OpenInTerminal(SelectedHost!.Block.Alias, _file.SshFlagPath);
    }

    [RelayCommand(CanExecute = nameof(CanUseSsh))]
    private async Task TestAsync()
    {
        var alias = SelectedHost!.Block.Alias;
        IsBusy = true;
        Status = $"Testing {alias}…";
        string? preview = null;
        try
        {
            preview = await _file.WritePreviewAsync(_doc);
            var result = await _cli.TestConnectionAsync(alias, preview);
            Status = result.Success
                ? $"✅ {alias}: connected and logged in with key/agent."
                : $"❌ {alias}: {FirstLine(result.Message)}";
        }
        finally
        {
            DeleteQuietly(preview);
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private async Task ResolveEffectiveAsync()
    {
        string? preview = null;
        try
        {
            preview = await _file.WritePreviewAsync(_doc);
            var result = await _cli.EffectiveConfigAsync(SelectedHost!.Block.Alias, preview);
            EffectiveConfig = result.Success ? result.StdOut : "ssh -G failed:\n" + result.Message;
        }
        finally
        {
            DeleteQuietly(preview);
        }
    }

    [RelayCommand]
    private void OpenSshFolder() => Process.Start(new ProcessStartInfo("explorer.exe", _file.Directory) { UseShellExecute = true });

    private bool HasSelection() => SelectedHost is not null;
    private bool HasEditableSelection() => SelectedHost is { Block.IsMatch: false };
    private bool CanUseSsh() => SelectedHost is { CanConnect: true };

    private static bool Confirm(string message)
        => MessageBox.Show(message, "SSH Manager", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private static string FirstLine(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "failed";

    private static void DeleteQuietly(string? path)
    {
        try { if (path is not null && File.Exists(path)) File.Delete(path); } catch (IOException) { }
    }

    public void Dispose() => _watcher?.Dispose();
}
