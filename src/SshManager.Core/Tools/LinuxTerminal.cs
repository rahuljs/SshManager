using System.Diagnostics;
using System.Text;

namespace SshManager.Core.Tools;

/// <summary>
/// Opens a terminal window on Linux. Everything runs through a short bash script that deletes itself, so no
/// terminal's own quoting rules matter. Scripts never contain a password.
/// </summary>
public static class LinuxTerminal
{
    /// <summary>Options that come before the command, per terminal program.</summary>
    private static readonly (string Program, Func<string, string[]> Options)[] Known =
    [
        ("gnome-terminal", t => ["--title", t, "--"]),
        ("ptyxis", t => ["--new-window", "--title", t, "--"]),
        ("kgx", t => ["--title", t, "--"]),
        ("konsole", t => ["-p", "tabtitle=" + t, "-e"]),
        ("xfce4-terminal", t => ["--title", t, "-x"]),
        ("mate-terminal", t => ["--title", t, "--"]),
        ("tilix", t => ["--title", t, "-e"]),
        ("kitty", t => ["--title", t]),
        ("alacritty", t => ["--title", t, "-e"]),
        ("x-terminal-emulator", t => ["-T", t, "-e"]),
        ("xterm", t => ["-T", t, "-e"]),
    ];

    /// <summary>The desktop's own terminal first, then any other that is installed. Null when there is none.</summary>
    public static (string Path, string[] Options)? Choose(string title, string? desktop, Func<string, string?> find)
    {
        var first = desktop?.ToUpperInvariant() switch
        {
            { } d when d.Contains("KDE") => "konsole",
            { } d when d.Contains("XFCE") => "xfce4-terminal",
            { } d when d.Contains("MATE") => "mate-terminal",
            _ => "gnome-terminal",
        };
        foreach (var (program, options) in Known.OrderBy(k => k.Program == first ? 0 : 1))
            if (find(program) is { } path) return (path, options(title));
        return null;
    }

    /// <summary>Quotes one word for bash.</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    public static string BuildScript(string body)
        => "#!/bin/bash\nrm -f -- \"$0\"\n" + body.Replace("\r\n", "\n").TrimEnd('\n') + "\n";

    public static void Run(string title, string body)
    {
        var terminal = Choose(title, Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"), Platform.FindOnPath)
                       ?? throw new InvalidOperationException("No terminal program was found. Install gnome-terminal, konsole or xterm.");
        var script = WriteScript(body);
        var psi = new ProcessStartInfo(terminal.Path) { UseShellExecute = false };
        foreach (var a in terminal.Options) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("/bin/bash");
        psi.ArgumentList.Add(script);
        Process.Start(psi);
    }

    /// <summary>Only this user can read or change the script, from the moment it exists.</summary>
    public static string WriteScript(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"sshmanager-{Guid.NewGuid():N}.sh");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        stream.Write(new UTF8Encoding(false).GetBytes(BuildScript(body)));
        return path;
    }
}
