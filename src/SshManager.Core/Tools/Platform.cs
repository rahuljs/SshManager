using System.Diagnostics;

namespace SshManager.Core.Tools;

/// <summary>The few things that differ between the Windows and the Linux app: names shown to the user, and how programs are found and opened.</summary>
public static class Platform
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    public static string PasswordStore => IsWindows ? "Windows Credential Manager" : "your login keyring";
    public static string Trash => IsWindows ? "Recycle Bin" : "Trash";
    public static string OpenSsh => IsWindows ? "Windows OpenSSH" : "OpenSSH";
    public static string TerminalExamples => IsWindows ? "Windows Terminal, PowerShell, VS Code's terminal" : "GNOME Terminal, Konsole, VS Code's terminal";
    /// <summary>Line ending for a config file that does not exist yet.</summary>
    public static string NewLine => IsWindows ? "\r\n" : "\n";

    /// <summary>Full path of a program on PATH, or null.</summary>
    public static string? FindOnPath(string program)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), program);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { /* odd PATH entry */ }
        }
        return null;
    }

    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        if (IsWindows) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { path }, UseShellExecute = false });
    }

    /// <summary>Opens Remote Desktop. Sign-in happens in that program.</summary>
    public static void OpenRemoteDesktop(string address)
    {
        if (IsWindows)
        {
            Process.Start(new ProcessStartInfo("mstsc.exe") { ArgumentList = { "/v:" + address }, UseShellExecute = false });
            return;
        }
        if (FindOnPath("remmina") is { } remmina)
            Process.Start(new ProcessStartInfo(remmina) { ArgumentList = { "-c", "rdp://" + address }, UseShellExecute = false });
        else if ((FindOnPath("xfreerdp3") ?? FindOnPath("xfreerdp")) is { } freerdp)
            Process.Start(new ProcessStartInfo(freerdp) { ArgumentList = { "/v:" + address }, UseShellExecute = false });
        else throw new InvalidOperationException("install Remmina or FreeRDP to open Remote Desktop connections.");
    }
}
