using System.Text.Json;
using SshManager.Core.Config;

namespace SshManager.Core.Transfer;

/// <summary>One host found in an import file.</summary>
/// <param name="Risks">Lines that can run a program on this PC (or hide something): never imported without a deliberate tick.</param>
/// <param name="Notices">Things worth knowing that are not dangerous by themselves.</param>
public sealed record ImportEntry(ConfigBlock Block, HostExtras Extras, IReadOnlyList<string> Risks, IReadOnlyList<string> Notices)
{
    public bool AffectsOtherHosts => Block.IsWildcard;
}

public sealed record ImportFile(IReadOnlyList<ImportEntry> Entries, IReadOnlyList<string> Notes);

public enum ImportStatus { New, Same, NameTaken }

/// <summary>
/// Reads an export file or any ssh config. The file is untrusted: it is only parsed as text here and never handed to ssh
/// (even "ssh -G" runs <c>Match exec</c> lines).
/// </summary>
public static class HostImporter
{
    public const int MaxBytes = 5 * 1024 * 1024;

    /// <exception cref="FormatException">With a message for the user.</exception>
    public static ImportFile Read(string text)
    {
        if (text.Contains('\0')) throw new FormatException("This isn't a text file.");
        var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith("-----BEGIN", StringComparison.Ordinal))
            throw new FormatException("This is a key file, not a list of hosts.");

        Dictionary<string, HostExtras?> extras = new(StringComparer.OrdinalIgnoreCase);
        if (trimmed.StartsWith('{'))
        {
            ExportFile? file;
            try { file = JsonSerializer.Deserialize<ExportFile>(trimmed, HostExporter.Json); }
            catch (JsonException) { throw new FormatException("The file is damaged or isn't an SSH Manager export."); }
            if (file?.App != ExportFile.AppName || file.Config is null) throw new FormatException("This isn't an SSH Manager export.");
            if (file.Format > ExportFile.CurrentFormat) throw new FormatException("This file was made by a newer SSH Manager. Update this copy first.");
            text = file.Config;
            foreach (var (alias, e) in file.Extras ?? new()) extras[alias] = e;
        }

        var doc = SshConfigDocument.Parse(text);
        if (doc.Blocks.Count == 0) throw new FormatException("No hosts were found in this file.");

        var notes = new List<string>();
        int global = doc.Preamble.Count(l => l.Kind == LineKind.Directive && !l.IsKeyword("Include"));
        if (global > 0) notes.Add($"{global} setting{(global == 1 ? "" : "s")} above the first host (for every host) will not be imported.");
        if (doc.Includes.Any()) notes.Add("Include lines are not followed or imported. Import those files separately.");

        var entries = new List<ImportEntry>();
        foreach (var block in doc.Blocks)
        {
            block.Remove("Include");
            while (block.Body.Count > 0 && block.Body[^1].Kind == LineKind.Blank) block.Body.RemoveAt(block.Body.Count - 1);
            var own = block.IsWildcard ? null : extras.GetValueOrDefault(block.Alias);
            entries.Add(new ImportEntry(block, (own ?? new HostExtras()).Cleaned(), Risks(block), Notices(block)));
        }
        return new ImportFile(entries, notes);
    }

    // ---------- safety ----------

    private static List<string> Risks(ConfigBlock block)
    {
        var list = new List<string>();
        foreach (var line in block.AllLines)
        {
            // Quoted keywords and control characters are read by ssh in ways this parser (and the eye) may not expect.
            bool odd = line.Raw.Any(c => char.IsControl(c) && c != '\t') ||
                       line.Kind == LineKind.Directive && !line.Keyword.All(char.IsAsciiLetterOrDigit);
            if (odd || RunsProgram(line) || UsesNetworkPath(line)) list.Add(new string(line.Raw.Trim().Select(c => char.IsControl(c) ? '\uFFFD' : c).ToArray()));
        }
        return list;
    }

    /// <summary>A file on another computer (\\server\share): just looking for it makes Windows log in there.</summary>
    public static bool IsNetworkPath(string path)
    {
        var p = path.Trim().Trim('"').Replace('/', '\\');
        return p.StartsWith(@"\\", StringComparison.Ordinal) && !p.StartsWith(@"\\.\", StringComparison.Ordinal);
    }

    private static bool UsesNetworkPath(ConfigLine line)
        => line.Kind == LineKind.Directive && !line.IsKeyword("RemoteCommand") && line.Value.Split(' ', '\t').Any(IsNetworkPath);

    private static bool RunsProgram(ConfigLine line)
    {
        if (line.Kind != LineKind.Directive) return false;
        var value = line.Value.Trim().Trim('"').ToLowerInvariant();
        return line.Keyword.ToLowerInvariant() switch
        {
            "match" => value.Contains("exec"),
            "proxycommand" or "knownhostscommand" or "pkcs11provider" or "smartcarddevice" => value != "none",
            "permitlocalcommand" => value != "no",
            "securitykeyprovider" => value != "internal",
            "localcommand" or "xauthlocation" => true,
            _ => false,
        };
    }

    private static List<string> Notices(ConfigBlock block)
    {
        var list = new List<string>();
        if (block.IsWildcard) list.Add("Also applies to your other hosts.");
        if (Value("StrictHostKeyChecking") is "no" or "off") list.Add("Doesn't check the server's identity (StrictHostKeyChecking).");
        if (Value("UserKnownHostsFile") is "/dev/null" or "none" or "nul") list.Add("Doesn't remember the server's identity (UserKnownHostsFile).");
        if (Value("ForwardAgent") is { } fa and not "no") list.Add($"Lets the server use your ssh-agent keys (ForwardAgent {fa}).");
        if (block.Get("RemoteCommand") is { } rc && Value("RemoteCommand") != "none") list.Add("Runs on the server when you connect: " + rc);
        foreach (var f in block.GetAll("RemoteForward")) list.Add("Lets the server reach something on your side (RemoteForward " + f + ").");
        return list;

        string? Value(string keyword) => block.Get(keyword)?.Trim('"').ToLowerInvariant();
    }

    /// <summary>
    /// Null when a Host line is usable. Names end up on ssh command lines and in terminal scripts, so a name from a file
    /// must not start with "-" or carry shell characters.
    /// </summary>
    public static string? NameProblem(string patterns)
    {
        var names = patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0) return "Give the host a name.";
        foreach (var n in names)
            if (n.StartsWith('-') || n.Any(c => char.IsControl(c) || "\"'`&|<>^%$;(){}\\,=#".Contains(c)))
                return $"\"{n}\" can't be used as a host name here. Use letters, digits, dots and dashes.";
        return null;
    }

    // ---------- comparing with the hosts already here ----------

    public static IEnumerable<string> Names(ConfigBlock block) => block.Patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The host here that the entry clashes with (shares a name), or null.</summary>
    public static ConfigBlock? FindExisting(ConfigBlock entry, IEnumerable<ConfigBlock> mine)
        => entry.IsMatch
            ? mine.FirstOrDefault(b => b.IsMatch && b.Patterns == entry.Patterns)
            : mine.FirstOrDefault(b => !b.IsMatch && Names(b).Intersect(Names(entry), StringComparer.OrdinalIgnoreCase).Any());

    public static ImportStatus Compare(ConfigBlock entry, ConfigBlock? mine, string sshDirectory)
        => mine is null ? ImportStatus.New
            : mine.Patterns == entry.Patterns && (mine.Group ?? "") == (entry.Group ?? "") && Settings(mine, sshDirectory).SequenceEqual(Settings(entry, sshDirectory))
                ? ImportStatus.Same : ImportStatus.NameTaken;

    private static readonly HashSet<string> DoesNotChangeTarget = new(StringComparer.OrdinalIgnoreCase)
    {
        "IdentityFile", "IdentitiesOnly", "CertificateFile", "AddKeysToAgent", "ServerAliveInterval", "ServerAliveCountMax", "TCPKeepAlive",
        "Compression", "ConnectTimeout", "ConnectionAttempts", "LocalForward", "RemoteForward", "DynamicForward", "ExitOnForwardFailure", "LogLevel",
    };

    /// <summary>
    /// True when both hosts log in to the same place in the same way. If not, a password saved for the name must not be
    /// reused: it would be sent to whatever server the file names.
    /// </summary>
    public static bool SameLoginTarget(ConfigBlock entry, ConfigBlock mine, string sshDirectory)
        => mine.Alias.Equals(entry.Alias, StringComparison.OrdinalIgnoreCase) &&
           Settings(mine, sshDirectory).Where(s => !DoesNotChangeTarget.Contains(s.Keyword))
               .SequenceEqual(Settings(entry, sshDirectory).Where(s => !DoesNotChangeTarget.Contains(s.Keyword)));

    private static IEnumerable<(string Keyword, string Value)> Settings(ConfigBlock block, string sshDirectory)
        => block.Directives.Where(l => !l.IsKeyword("Include")).Select(l =>
        {
            var value = l.Value.Trim().Trim('"');
            if (l.IsKeyword("IdentityFile") && value.Length > 0 && !value.Contains('%') && !value.Contains('$'))
            {
                try { value = HostValidator.ExpandPath(value, sshDirectory).ToLowerInvariant(); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { /* compare as written */ }
            }
            return (l.Keyword.ToLowerInvariant(), value);
        });
}
