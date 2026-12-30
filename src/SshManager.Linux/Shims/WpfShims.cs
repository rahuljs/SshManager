// The view models are shared with the Windows app and use a handful of WPF types. These are the same names on top of Avalonia,
// so those files compile here unchanged. Only what the view models use is implemented.
global using GridLength = Avalonia.Controls.GridLength;

using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace System.Windows
{
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Threading.Dispatcher Dispatcher { get; } = new();

        public static Window? MainWindow
            => (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
    }

    public static class Clipboard
    {
        public static void SetText(string text)
        {
            if (Application.MainWindow?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(text);
        }
    }
}

namespace System.Windows.Threading
{
    public enum DispatcherPriority { Background, Input }

    public sealed class Dispatcher
    {
        public void BeginInvoke(Action action) => Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    public sealed class DispatcherTimer
    {
        private readonly Avalonia.Threading.DispatcherTimer _timer = new();

        public DispatcherTimer() { }

        /// <summary>Like WPF, this constructor also starts the timer.</summary>
        public DispatcherTimer(TimeSpan interval, DispatcherPriority priority, EventHandler callback, Dispatcher dispatcher)
        {
            _timer = new(priority == DispatcherPriority.Background ? Avalonia.Threading.DispatcherPriority.Background : Avalonia.Threading.DispatcherPriority.Input)
            { Interval = interval };
            _timer.Tick += callback;
            _timer.Start();
        }

        public event EventHandler? Tick { add => _timer.Tick += value; remove => _timer.Tick -= value; }
        public TimeSpan Interval { get => _timer.Interval; set => _timer.Interval = value; }
        public void Start() => _timer.Start();
        public void Stop() => _timer.Stop();
    }
}

namespace System.ComponentModel
{
    public readonly record struct SortDescription(string PropertyName, ListSortDirection Direction);
}
