using WinForms = System.Windows.Forms;

namespace SshManager.App.Services;

/// <summary>Notification-area icon with one-click connect to favourites and recent hosts.</summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly Func<IReadOnlyList<string>> _favorites;
    private readonly Func<IReadOnlyList<string>> _recent;
    private readonly Action<string> _connect;
    private readonly Action _show;
    private readonly Action _quickConnect;
    private readonly Action _exit;
    private bool _balloonShown;

    public TrayService(Func<IReadOnlyList<string>> favorites, Func<IReadOnlyList<string>> recent,
        Action<string> connect, Action show, Action quickConnect, Action exit)
    {
        _favorites = favorites;
        _recent = recent;
        _connect = connect;
        _show = show;
        _quickConnect = quickConnect;
        _exit = exit;

        _icon = new WinForms.NotifyIcon
        {
            Text = "SSH Manager",
            Icon = LoadIcon(),
            ContextMenuStrip = new WinForms.ContextMenuStrip(),
            Visible = true,
        };
        _icon.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        _icon.DoubleClick += (_, _) => _show();
        BuildMenu();
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } icon) return icon;
        }
        catch { /* fall back below */ }
        return System.Drawing.SystemIcons.Application;
    }

    private void BuildMenu()
    {
        var menu = _icon.ContextMenuStrip!;
        menu.Items.Clear();

        void AddHosts(string title, IReadOnlyList<string> aliases)
        {
            if (aliases.Count == 0) return;
            menu.Items.Add(new WinForms.ToolStripLabel(title) { Enabled = false });
            foreach (var alias in aliases)
                menu.Items.Add("    " + alias, null, (_, _) => _connect(alias));
            menu.Items.Add(new WinForms.ToolStripSeparator());
        }

        var favorites = _favorites();
        AddHosts("Favourites", favorites);
        AddHosts("Recent", _recent().Where(r => !favorites.Contains(r, StringComparer.OrdinalIgnoreCase)).Take(5).ToList());

        menu.Items.Add("Quick connect…", null, (_, _) => _quickConnect());
        menu.Items.Add("Open SSH Manager", null, (_, _) => _show());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => _exit());
    }

    public void NotifyStillRunning()
    {
        if (_balloonShown) return;
        _balloonShown = true;
        _icon.ShowBalloonTip(3000, "SSH Manager is still running",
            "It's in the notification area. Right-click the icon to connect, or choose Exit to quit.", WinForms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
