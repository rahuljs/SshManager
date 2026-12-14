using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Tools;
using SshManager.Core.Tunnels;

namespace SshManager.App.Services;

public enum TunnelStatus { Stopped, Starting, Running, Failed }

/// <summary>One tunnel and its background <c>ssh -N</c> process.</summary>
public sealed partial class TunnelRunner(TunnelSpec spec, bool fromConfig) : ObservableObject
{
    private Process? _process;
    private string _lastError = "";
    private bool _stopping;

    public TunnelSpec Spec { get; } = spec;
    public bool FromConfig { get; } = fromConfig;
    public string ConfigForwards { get; init; } = "";

    [ObservableProperty] private TunnelStatus _status;
    [ObservableProperty] private string _statusText = "Stopped";

    public bool IsActive => Status is TunnelStatus.Running or TunnelStatus.Starting;
    public string Title => string.IsNullOrWhiteSpace(Spec.Name) ? Spec.Alias : Spec.Name;
    public string Description
    {
        get
        {
            var extra = Spec.LocalForwards.Count + Spec.RemoteForwards.Count + Spec.DynamicForwards.Count > 0 ? Spec.Summary : "";
            var parts = new[] { ConfigForwards, extra }.Where(s => s.Length > 0);
            return $"via {Spec.Alias} — {string.Join(", ", parts)}";
        }
    }

    public void Start(OpenSshCli cli, string? configPath)
    {
        if (IsActive) return;
        _stopping = false;
        _lastError = "";
        Status = TunnelStatus.Starting;
        StatusText = "Starting…";

        try
        {
            var process = cli.StartHidden(Spec.BuildArgs(configPath), Spec.Alias);
            process.EnableRaisingEvents = true;
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastError = e.Data.Trim(); };
            process.OutputDataReceived += (_, _) => { };
            process.Exited += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => OnExited(process));
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            _process = process;
        }
        catch (Exception ex)
        {
            Status = TunnelStatus.Failed;
            StatusText = ex.Message;
            return;
        }

        // ExitOnForwardFailure + BatchMode make failures exit within seconds; still alive = up.
        _ = Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(_ => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (Status == TunnelStatus.Starting && _process is { HasExited: false })
            {
                Status = TunnelStatus.Running;
                StatusText = $"Running since {DateTime.Now:t}";
                OnPropertyChanged(nameof(IsActive));
            }
        }));
        OnPropertyChanged(nameof(IsActive));
    }

    public void Stop()
    {
        if (_process is null) return;
        _stopping = true;
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }

    private void OnExited(Process process)
    {
        if (process != _process) return;
        int code = process.ExitCode;
        _process.Dispose();
        _process = null;

        if (_stopping)
        {
            Status = TunnelStatus.Stopped;
            StatusText = "Stopped";
        }
        else
        {
            Status = TunnelStatus.Failed;
            StatusText = string.IsNullOrEmpty(_lastError) ? $"ssh exited (code {code})" : _lastError;
        }
        OnPropertyChanged(nameof(IsActive));
    }
}
