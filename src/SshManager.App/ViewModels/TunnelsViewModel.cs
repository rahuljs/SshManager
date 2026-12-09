using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Dialogs;
using SshManager.App.Services;
using SshManager.Core.State;
using SshManager.Core.Tunnels;

namespace SshManager.App.ViewModels;

public sealed partial class TunnelsViewModel : ObservableObject
{
    private readonly ConfigSession _session;
    private readonly AppState _state;
    private readonly Action _saveState;
    private readonly ToastService _toast;
    private readonly DialogService _dialogs;
    private readonly HostsViewModel _hosts;

    public TunnelsViewModel(ConfigSession session, AppState state, Action saveState, ToastService toast, DialogService dialogs, HostsViewModel hosts)
    {
        _session = session;
        _state = state;
        _saveState = saveState;
        _toast = toast;
        _dialogs = dialogs;
        _hosts = hosts;
        session.Reloaded += (_, _) => Rebuild();
        session.Changed += (_, _) => Rebuild();
    }

    public ObservableCollection<TunnelRunner> Tunnels { get; } = new();
    public int RunningCount => Tunnels.Count(t => t.IsActive);
    public bool IsEmpty => Tunnels.Count == 0;

    /// <summary>Tunnels = hosts with forwards in their config + ad-hoc tunnels saved in app state. Running ones are kept.</summary>
    public void Rebuild()
    {
        var existing = Tunnels.ToDictionary(t => t.Spec.Id);
        var next = new List<TunnelRunner>();

        foreach (var (_, block) in _session.AllBlocks.Where(x => !x.Block.IsWildcard))
        {
            var forwards = block.GetAll("LocalForward").Select(f => "L " + f)
                .Concat(block.GetAll("RemoteForward").Select(f => "R " + f))
                .Concat(block.GetAll("DynamicForward").Select(f => "D " + f))
                .ToList();
            if (forwards.Count == 0) continue;

            var id = "config:" + block.Alias;
            next.Add(existing.TryGetValue(id, out var runner) && runner.FromConfig && runner.ConfigForwards == string.Join(", ", forwards)
                ? runner
                : Replace(existing, id, new TunnelRunner(new TunnelSpec { Id = id, Alias = block.Alias, Name = block.Alias }, fromConfig: true)
                {
                    ConfigForwards = string.Join(", ", forwards),
                }));
        }

        foreach (var spec in _state.Tunnels)
            next.Add(existing.TryGetValue(spec.Id, out var runner) ? runner : new TunnelRunner(spec, fromConfig: false));

        // Tunnels that disappeared (host deleted/renamed) are stopped.
        foreach (var gone in Tunnels.Where(t => !next.Contains(t))) gone.Stop();

        if (next.SequenceEqual(Tunnels)) return;
        Tunnels.Clear();
        foreach (var t in next)
        {
            t.PropertyChanged -= OnRunnerChanged;
            t.PropertyChanged += OnRunnerChanged;
            Tunnels.Add(t);
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(RunningCount));
    }

    private static TunnelRunner Replace(Dictionary<string, TunnelRunner> existing, string id, TunnelRunner fresh)
    {
        if (existing.TryGetValue(id, out var old)) old.Stop();
        return fresh;
    }

    private void OnRunnerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TunnelRunner.Status) || sender is not TunnelRunner runner) return;
        OnPropertyChanged(nameof(RunningCount));
        if (runner.Status == TunnelStatus.Failed) _toast.Error($"Tunnel {runner.Title} failed: {runner.StatusText}");
        else if (runner.Status == TunnelStatus.Running) _toast.Success($"Tunnel {runner.Title} is up.");
    }

    [RelayCommand]
    private void Start(TunnelRunner? runner)
    {
        if (runner is null) return;
        if (_session.IsDirty) _toast.Warning("Tunnels use the saved config — save first to include your latest edits.");
        runner.Start(_session.Cli, _session.SshFlagPath);
    }

    [RelayCommand]
    private void Stop(TunnelRunner? runner) => runner?.Stop();

    [RelayCommand]
    public void StopAll()
    {
        foreach (var t in Tunnels) t.Stop();
    }

    [RelayCommand]
    private void AddTunnel()
    {
        var model = new AddTunnelModel(_hosts.Hosts.Where(h => h.CanConnect).Select(h => h.Alias).ToList());
        if (!_dialogs.ShowForm("New tunnel", new AddTunnelView { DataContext = model }, "Add tunnel", model.Validate)) return;

        _state.Tunnels.Add(model.ToSpec());
        _saveState();
        Rebuild();
        _toast.Success("Tunnel added. Press Start to open it.");
    }

    [RelayCommand]
    private void RemoveTunnel(TunnelRunner? runner)
    {
        if (runner is null || runner.FromConfig) return;
        runner.Stop();
        _state.Tunnels.RemoveAll(s => s.Id == runner.Spec.Id);
        _saveState();
        Rebuild();
    }
}

public sealed partial class AddTunnelModel(IReadOnlyList<string> hosts) : ObservableObject
{
    public IReadOnlyList<string> Hosts { get; } = hosts;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string? _host;
    [ObservableProperty] private string _localForwards = "";
    [ObservableProperty] private string _dynamicPort = "";

    private IEnumerable<string> LocalLines => LocalForwards.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public string? Validate()
    {
        if (string.IsNullOrEmpty(Host)) return "Choose the host to tunnel through.";
        if (!LocalLines.Any() && string.IsNullOrWhiteSpace(DynamicPort)) return "Add at least one forward or a SOCKS port.";
        foreach (var line in LocalLines)
            if (TunnelSpec.Normalize(line).Split(':').Length < 3)
                return $"\"{line}\" should look like 8080 localhost:80";
        if (!string.IsNullOrWhiteSpace(DynamicPort) && !int.TryParse(DynamicPort.Trim(), out _))
            return "SOCKS port must be a number.";
        return null;
    }

    public TunnelSpec ToSpec() => new()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? Host! : Name.Trim(),
        Alias = Host!,
        LocalForwards = LocalLines.ToList(),
        DynamicForwards = string.IsNullOrWhiteSpace(DynamicPort) ? [] : [DynamicPort.Trim()],
    };
}
