using Microsoft.Win32;
using SshManager.Core.Import;

namespace SshManager.App.Services;

/// <summary>Reads PuTTY's saved sessions (read-only) from HKCU\Software\SimonTatham\PuTTY\Sessions.</summary>
public static class PuttyRegistry
{
    private const string SessionsKey = @"Software\SimonTatham\PuTTY\Sessions";

    public static IReadOnlyList<PuttySession> ReadSessions()
    {
        using var root = Registry.CurrentUser.OpenSubKey(SessionsKey, writable: false);
        if (root is null) return [];

        var sessions = new List<PuttySession>();
        foreach (var name in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(name, writable: false);
            if (key is null) continue;
            var values = key.GetValueNames().ToDictionary(v => v, v => key.GetValue(v), StringComparer.OrdinalIgnoreCase);
            if (PuttyImporter.Map(name, values) is { } session) sessions.Add(session);
        }
        return sessions.OrderBy(s => s.SessionName, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
