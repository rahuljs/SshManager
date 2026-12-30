using System.Diagnostics;
using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using SshManager.App.Dialogs;
using SshManager.Core.Diff;
using SshManager.Core.Import;
using SshManager.Core.Tools;

namespace SshManager.App.Services;

public sealed record FileDiff(string FileName, IReadOnlyList<DiffLine> Lines);

/// <summary>All modal UI goes through here. The shared view models expect an answer straight away, so these calls wait for it.</summary>
public sealed class DialogService
{
    private static Window? Owner => System.Windows.Application.MainWindow;

    public bool Confirm(string title, string message, string yes = "Yes", bool danger = false)
        => DialogWindow.Show(Owner, title, message, yes, close: "Cancel", danger: danger) == DialogChoice.Primary;

    public DialogChoice Ask(string title, string message, string primary, string secondary, string close = "Cancel")
        => DialogWindow.Show(Owner, title, message, primary, secondary, close);

    public void Info(string title, string message) => DialogWindow.Show(Owner, title, message, "OK", close: "Close");

    public bool ShowForm(string title, object content, string primary, Func<string?>? validate = null)
        => DialogWindow.Show(Owner, title, content, primary, validate: validate) == DialogChoice.Primary;

    public bool ReviewChanges(IReadOnlyList<FileDiff> diffs)
        => DialogWindow.Show(Owner, "Review changes", new ReviewChangesView { DataContext = diffs }, "Save") == DialogChoice.Primary;

    public string? PickSaveFile(string title, string fileName, string filter)
    {
        if (Owner is not { } owner) return null;
        var types = Types(filter);
        return Wait(owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = fileName, FileTypeChoices = types, ShowOverwritePrompt = true,
            DefaultExtension = Path.GetExtension(fileName).TrimStart('.'),
        }))?.TryGetLocalPath();
    }

    public string? PickOpenFile(string title, string filter)
        => Owner is not { } owner ? null
            : Wait(owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = Types(filter) }))?.FirstOrDefault()?.TryGetLocalPath();

    /// <summary>"Name|*.a;*.b|Other|*.*" as Windows writes it.</summary>
    private static List<FilePickerFileType> Types(string filter)
    {
        var parts = filter.Split('|');
        return Enumerable.Range(0, parts.Length / 2)
            .Select(i => new FilePickerFileType(parts[i * 2]) { Patterns = parts[i * 2 + 1].Split(';').Select(p => p == "*.*" ? "*" : p).ToList() }).ToList();
    }

    /// <summary>Keeps the window responsive until the task ends.</summary>
    internal static T? Wait<T>(Task<T> task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false));
            Dispatcher.UIThread.PushFrame(frame);
        }
        return task.GetAwaiter().GetResult();
    }
}

/// <summary>PuTTY import reads the Windows registry, so it is not offered on Linux.</summary>
public static class PuttyRegistry
{
    public static IReadOnlyList<PuttySession> ReadSessions() => [];
}

/// <summary>Moves files to the desktop's Trash (restorable) instead of deleting them.</summary>
public static class RecycleBin
{
    public static bool Send(IEnumerable<string> paths)
    {
        var existing = paths.Where(File.Exists).ToList();
        if (existing.Count == 0) return true;
        try
        {
            var psi = new ProcessStartInfo("gio") { ArgumentList = { "trash", "--" }, UseShellExecute = false };
            foreach (var p in existing) psi.ArgumentList.Add(p);
            using var process = Process.Start(psi)!;
            return process.WaitForExit(10_000) && process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // gio missing: nothing was removed
    }
}

/// <summary>"Start when I log in": a desktop entry in ~/.config/autostart. The property keeps its Windows name because the page's view model is shared.</summary>
public static class WindowsIntegration
{
    private static string Entry => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "autostart", "sshmanager.desktop");

    public static bool IsStartWithWindowsEnabled() => File.Exists(Entry);

    public static void SetStartWithWindows(bool enabled)
    {
        if (!enabled) { File.Delete(Entry); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(Entry)!);
        File.WriteAllText(Entry, $"[Desktop Entry]\nType=Application\nName=SSH Manager\nExec=\"{Environment.ProcessPath}\" --tray\nIcon=sshmanager\nX-GNOME-Autostart-enabled=true\n",
            new UTF8Encoding(false));
    }
}

/// <summary>Embedded syntax colours, shared with the Windows app.</summary>
public static class Syntax
{
    private static readonly Dictionary<string, IHighlightingDefinition?> Cache = new();
    public static IHighlightingDefinition? SshConfig => Load("SshConfig");
    public static IHighlightingDefinition? Log => Load("Log");

    private static IHighlightingDefinition? Load(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        using var stream = typeof(Syntax).Assembly.GetManifestResourceStream($"SshManager.App.Assets.{name}.xshd");
        if (stream is null) return Cache[name] = null;
        using var reader = XmlReader.Create(stream);
        return Cache[name] = HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}

/// <summary>Light and dark colours. The brushes in App.axaml stay the same objects and only change colour, so everything on screen follows.</summary>
public static class ThemeService
{
    // name, dark, light
    private static readonly (string Name, string Dark, string Light)[] Colors =
    [
        ("TextFillColorPrimaryBrush", "#FFFFFF", "#E4000000"),
        ("TextFillColorSecondaryBrush", "#C5FFFFFF", "#B0000000"),
        ("TextFillColorTertiaryBrush", "#A0FFFFFF", "#99000000"),
        ("AccentTextFillColorPrimaryBrush", "#FFC83D", "#9A6700"),
        ("AppBackgroundBrush", "#1F2023", "#F3F3F3"),
        ("CardBackgroundFillColorDefaultBrush", "#0DFFFFFF", "#B3FFFFFF"),
        ("CardStrokeColorDefaultBrush", "#19000000", "#0F000000"),
        ("ControlFillColorDefaultBrush", "#0FFFFFFF", "#FFFFFF"),
        ("ControlFillColorSecondaryBrush", "#15FFFFFF", "#0D000000"),
        ("ControlFillColorTertiaryBrush", "#14FFFFFF", "#0F000000"),
        ("ControlStrokeColorDefaultBrush", "#18FFFFFF", "#1F000000"),
        // Avalonia's own names for box backgrounds and borders
        ("TextControlBackground", "#0FFFFFFF", "#FFFFFF"),
        ("TextControlBackgroundPointerOver", "#18FFFFFF", "#FFFFFF"),
        ("TextControlBackgroundFocused", "#0FFFFFFF", "#FFFFFF"),
        ("TextControlBorderBrush", "#30FFFFFF", "#38000000"),
        ("TextControlBorderBrushPointerOver", "#50FFFFFF", "#60000000"),
        ("ComboBoxBackground", "#0FFFFFFF", "#FFFFFF"),
        ("ComboBoxBackgroundPointerOver", "#18FFFFFF", "#FFFFFF"),
        ("ComboBoxBorderBrush", "#30FFFFFF", "#38000000"),
        ("ComboBoxBorderBrushPointerOver", "#50FFFFFF", "#60000000"),
        ("SelectionBrush", "#33FFC83D", "#40E0A100"),
        ("SolidBackgroundFillColorBaseBrush", "#26272B", "#FAFAFA"),
        ("SolidBackgroundFillColorSecondaryBrush", "#1F2023", "#EEEEEE"),
        ("SolidBackgroundFillColorTertiaryBrush", "#303136", "#FFFFFF"),
        ("SystemFillColorCriticalBrush", "#FF99A4", "#C42B1C"),
        ("SystemFillColorCautionBrush", "#FCE100", "#8A5A00"),
        ("SystemFillColorCriticalBackgroundBrush", "#442726", "#FDE7E9"),
        ("SystemFillColorCautionBackgroundBrush", "#433519", "#FFF4CE"),
        ("SystemFillColorAttentionBackgroundBrush", "#1C3246", "#DFEEFB"),
        ("SystemFillColorSuccessBackgroundBrush", "#1F3A24", "#DFF6DD"),
    ];

    private static bool _watching;

    public static void Apply(string theme, Window window)
    {
        var app = Application.Current!;
        app.RequestedThemeVariant = theme switch { "Light" => ThemeVariant.Light, "Dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
        if (!_watching) { app.ActualThemeVariantChanged += (_, _) => Paint(app); _watching = true; }
        Paint(app);
    }

    public static void Paint(Application app)
    {
        bool dark = app.ActualThemeVariant != ThemeVariant.Light;
        foreach (var (name, d, l) in Colors)
        {
            var color = Color.Parse(dark ? d : l);
            if (app.Resources.TryGetValue(name, out var existing) && existing is SolidColorBrush brush) brush.Color = color;
            else app.Resources[name] = new SolidColorBrush(color);
        }
    }
}

/// <summary>Panel icon with one-click connect to favourites and recent hosts.</summary>
public sealed class TrayService : IDisposable
{
    private readonly TrayIcon _icon;
    private readonly Action _rebuild;

    public TrayService(Func<IReadOnlyList<string>> favorites, Func<IReadOnlyList<string>> recent, Action<string> connect, Action show, Action quickConnect, Action exit)
    {
        var menu = new NativeMenu();
        NativeMenuItem Item(string text, Action action, bool enabled = true)
        {
            var item = new NativeMenuItem(text) { IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
        _rebuild = () =>
        {
            menu.Items.Clear();
            void Hosts(string title, IReadOnlyList<string> aliases)
            {
                if (aliases.Count == 0) return;
                menu.Items.Add(Item(title, () => { }, enabled: false));
                foreach (var alias in aliases) menu.Items.Add(Item("    " + alias, () => connect(alias)));
                menu.Items.Add(new NativeMenuItemSeparator());
            }
            var starred = favorites();
            Hosts("Favourites", starred);
            Hosts("Recent", recent().Where(r => !starred.Contains(r, StringComparer.OrdinalIgnoreCase)).Take(5).ToList());
            menu.Items.Add(Item("Quick connect…", quickConnect));
            menu.Items.Add(Item("Open SSH Manager", show));
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Exit", exit));
        };
        _rebuild();
        _icon = new TrayIcon { ToolTipText = "SSH Manager", Icon = AppIcon(), Menu = menu, IsVisible = true };
        _icon.Clicked += (_, _) => show();
    }

    public static WindowIcon AppIcon() => new(AssetLoader.Open(new Uri("avares://sshmanager/Assets/app.png")));

    /// <summary>The menu is sent to the panel ahead of time, so it is rebuilt whenever favourites or recent hosts may have changed.</summary>
    public void Update() => _rebuild();

    public void Dispose() => _icon.Dispose();
}
