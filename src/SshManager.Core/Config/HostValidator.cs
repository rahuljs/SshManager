using System.Net;

namespace SshManager.Core.Config;

/// <summary>Field checks for the host form. Errors block the edit; warnings are shown but allowed.</summary>
public static class HostValidator
{
    public static string? ValidatePatterns(string? patterns, Func<string, bool> takenByAnotherHost)
    {
        if (string.IsNullOrWhiteSpace(patterns)) return "Alias is required.";
        if (patterns.Contains('"')) return "Quotes are not supported here; use the Raw tab.";
        var taken = patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(takenByAnotherHost);
        return taken is null ? null : $"\"{taken}\" is already used by another host.";
    }

    public static string? ValidatePort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return int.TryParse(value.Trim(), out var port) && port is >= 1 and <= 65535 ? null : "Port must be a number from 1 to 65535.";
    }

    public static string? ValidateSeconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return int.TryParse(value.Trim(), out var n) && n >= 0 ? null : "Must be a whole number of seconds.";
    }

    public static string? ValidateYesNo(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().ToLowerInvariant() is "yes" or "no" ? null : "Use yes or no.";
    }

    public static string? IdentityFileWarning(string? value, string sshDirectory)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('%') || value.Contains('$')) return null;
        var path = ExpandPath(value.Trim().Trim('"'), sshDirectory);
        return File.Exists(path) ? null : "Key file not found: " + path;
    }

    public static string? ProxyJumpWarning(string? value, Func<string, bool> isKnownAlias)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var hop in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var host = hop.Contains('@') ? hop[(hop.LastIndexOf('@') + 1)..] : hop;
            if (host.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) continue;
            var name = host.Split(':')[0];
            bool looksReal = hop.Contains('@') || name.Contains('.') || IPAddress.TryParse(name, out _);
            if (!looksReal && !isKnownAlias(name)) return $"\"{name}\" is not a host in this config.";
        }
        return null;
    }

    /// <summary>Expands ~ the way ssh does; ~/.ssh maps to the configured ssh directory.</summary>
    public static string ExpandPath(string path, string sshDirectory)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var prefix in new[] { "~/.ssh/", "~\\.ssh\\" })
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(Path.Combine(sshDirectory, path[prefix.Length..]));
        if (path.StartsWith('~')) return Path.GetFullPath(home + path[1..]);
        return Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(sshDirectory, path));
    }
}
