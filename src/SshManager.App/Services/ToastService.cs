using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SshManager.App.Services;

public enum ToastKind { Info, Success, Warning, Error }

/// <summary>A single non-blocking message at the bottom of the window, with an optional action (e.g. Undo).</summary>
public sealed partial class ToastService : ObservableObject
{
    private readonly DispatcherTimer _timer = new();
    private Action? _action;

    public ToastService()
    {
        _timer.Tick += (_, _) => Close();
    }

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private ToastKind _kind;
    [ObservableProperty] private string? _actionText;

    public void Show(string message, ToastKind kind = ToastKind.Info, string? actionText = null, Action? action = null, int seconds = 5)
    {
        Message = message;
        Kind = kind;
        ActionText = actionText;
        _action = action;
        IsOpen = true;
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(kind == ToastKind.Error ? Math.Max(seconds, 10) : seconds);
        _timer.Start();
    }

    public void Success(string message) => Show(message, ToastKind.Success);
    public void Error(string message) => Show(message, ToastKind.Error);
    public void Warning(string message) => Show(message, ToastKind.Warning);

    [RelayCommand]
    private void RunAction()
    {
        var action = _action;
        Close();
        action?.Invoke();
    }

    [RelayCommand]
    private void Close()
    {
        _timer.Stop();
        IsOpen = false;
        _action = null;
    }
}
