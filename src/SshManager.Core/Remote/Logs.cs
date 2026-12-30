using System.Text.RegularExpressions;
using SshManager.Core.Tools;

namespace SshManager.Core.Remote;

public sealed record LogFile(string Path, long Size, DateTime Modified, bool Readable)
{
    public bool IsEventLog => Path.StartsWith("eventlog:", StringComparison.OrdinalIgnoreCase);
    public string Name => IsEventLog ? Path["eventlog:".Length..] + " event log" : System.IO.Path.GetFileName(Path.Replace('\\', '/'));
    public string Folder => IsEventLog ? "Windows Event Viewer (errors & warnings)" : Path[..Math.Max(0, Path.Replace('\\', '/').LastIndexOf('/'))];
    public string Kind => LogProbe.KindOf(Path);
    public string SizeText => IsEventLog ? "" : SystemInfo.FormatKb(Math.Max(1, Size / 1024));
    public string ModifiedText => Modified == DateTime.MinValue ? "" : Modified.ToString("g");
    public bool IsLarge => Size > 50L * 1024 * 1024;

    /// <summary>What screen readers say for this row.</summary>
    public override string ToString() => $"{Name}, {Folder}";
}

public enum LogLevel { Other, Notice, Warning, Error }

/// <summary>One log entry: a line plus its continuation lines (stack traces).</summary>
public sealed record LogEntry(LogLevel Level, string Text, string Key);

public sealed record LogGroup(LogLevel Level, string Message, int Count, string FirstSeen, string LastSeen, string Key)
{
    public string CountText => Count.ToString("N0") + "×";
    public string SeenText => FirstSeen == LastSeen || FirstSeen.Length == 0 ? LastSeen : $"{FirstSeen}  →  {LastSeen}";
}

/// <summary>Finds and reads error logs over ssh (read-only: find, stat, tail / Get-Content, Get-WinEvent).</summary>
public static class LogProbe
{
    public const string DiscoverLinux = """
        {
          find "$HOME" /var/www -maxdepth 6 \( -name node_modules -o -name vendor -o -name .git -o -name .cache -o -name .trash -o -name mail \) -prune -o \
            -type f \( -name error_log -o -name php_errorlog -o -name 'php-errors.log' -o -name 'error.log' -o -name '*.error.log' -o -name 'laravel*.log' -o -name debug.log \) -print 2>/dev/null
          for g in /var/log/nginx/error.log /var/log/apache2/error.log /var/log/httpd/error_log /var/log/php*-fpm.log /var/log/php-fpm/error.log \
                   /var/log/mysql/error.log /var/log/mysqld.log /var/log/mariadb/mariadb.log /usr/local/lsws/logs/error.log \
                   /var/log/syslog /var/log/messages /var/log/auth.log /var/log/secure; do
            [ -f "$g" ] && echo "$g"
          done
        } | sort -u | head -n 300 | while IFS= read -r f; do
          if [ -r "$f" ]; then echo "LOG=$(stat -c '%s|%Y' "$f" 2>/dev/null || echo '0|0')|$f"; else echo "NOREAD=$f"; fi
        done
        """;

    public const string DiscoverWindows = """
        'LOG=0|0|eventlog:Application'
        'LOG=0|0|eventlog:System'
        foreach ($r in 'C:\inetpub\logs\LogFiles','C:\Windows\System32\LogFiles\HTTPERR','C:\php','C:\xampp\apache\logs','C:\xampp\php\logs','C:\nginx\logs') {
          if (Test-Path $r) {
            Get-ChildItem $r -Recurse -File -Include *.log,error_log,php_errors.log | Sort-Object LastWriteTime -Descending | Select-Object -First 15 |
              ForEach-Object { "LOG=$($_.Length)|$([DateTimeOffset]::new($_.LastWriteTimeUtc).ToUnixTimeSeconds())|$($_.FullName)" }
          }
        }
        """;

    public static string ReadLinux(string path, int lines) => $"tail -n {lines} -- {RemoteShell.ShQuote(path)}";

    public static string ReadWindows(string path, int lines)
    {
        if (path.StartsWith("eventlog:", StringComparison.OrdinalIgnoreCase))
        {
            var log = RemoteShell.PsQuote(path["eventlog:".Length..]);
            return "$names = @{1='Critical';2='Error';3='Warning'}\r\n" +
                   $"Get-WinEvent -FilterHashtable @{{LogName={log}; Level=1,2,3}} -MaxEvents {lines} | Sort-Object TimeCreated | ForEach-Object {{ " +
                   "\"$($_.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss')) [$($names[[int]$_.Level])] $($_.ProviderName): $((\"$($_.Message)\" -split \"`r?`n\")[0])\" }";
        }
        return $"Get-Content -LiteralPath {RemoteShell.PsQuote(path)} -Tail {lines}";
    }

    public static async Task<(IReadOnlyList<LogFile> Files, string? Error)> DiscoverAsync(
        OpenSshCli cli, string alias, string? configPath, DeviceType type, CancellationToken ct = default)
    {
        var run = await RemoteShell.RunAsync(cli, alias, configPath, type, DiscoverLinux, DiscoverWindows, TimeSpan.FromSeconds(90), ct);
        return run.Ok ? (ParseDiscovery(run.Output), null) : ([], run.Error);
    }

    public static async Task<(string Text, string? Error)> ReadAsync(
        OpenSshCli cli, string alias, string? configPath, DeviceType type, string path, int lines, CancellationToken ct = default)
    {
        var run = await RemoteShell.RunAsync(cli, alias, configPath, type, ReadLinux(path, lines), ReadWindows(path, lines), TimeSpan.FromSeconds(60), ct);
        return run.Ok ? (run.Output.Replace("\r\n", "\n").TrimEnd('\n'), null) : ("", run.Error);
    }

    public static IReadOnlyList<LogFile> ParseDiscovery(string output)
    {
        var files = new List<LogFile>();
        foreach (var line0 in output.Split('\n'))
        {
            var line = line0.TrimEnd('\r');
            if (line.StartsWith("NOREAD="))
            {
                files.Add(new LogFile(line[7..], 0, DateTime.MinValue, false));
                continue;
            }
            if (!line.StartsWith("LOG=")) continue;
            var p = line[4..].Split('|', 3);
            if (p.Length < 3) continue;
            long.TryParse(p[0], out var size);
            long.TryParse(p[1], out var epoch);
            var modified = epoch > 0 ? DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime : DateTime.MinValue;
            files.Add(new LogFile(p[2], size, modified, true));
        }
        // Event logs first, then most recently written; unreadable ones last.
        return files.OrderByDescending(f => f.IsEventLog).ThenByDescending(f => f.Readable).ThenByDescending(f => f.Modified).ToList();
    }

    public static string KindOf(string path)
    {
        var p = path.Replace('\\', '/').ToLowerInvariant();
        if (p.StartsWith("eventlog:")) return "Windows";
        if (p.Contains("/storage/logs/") || p.Contains("laravel")) return "Laravel";
        if (p.Contains("/wp-content/")) return "WordPress";
        if (p.EndsWith("/error_log") || p.Contains("php")) return "PHP";
        if (p.Contains("nginx") || p.Contains("apache") || p.Contains("httpd") || p.Contains("lsws") || p.Contains("inetpub") || p.Contains("httperr")) return "Web server";
        if (p.Contains("mysql") || p.Contains("mariadb")) return "Database";
        if (p.EndsWith("auth.log") || p.EndsWith("/secure")) return "Logins";
        if (p.StartsWith("/var/log/")) return "System";
        return "App";
    }
}

/// <summary>Severity detection, stack-trace folding and grouping of repeated errors.</summary>
public static partial class LogAnalyzer
{
    // Explicit severity tags (PHP, Apache/nginx, Laravel/Monolog, Windows events, generic upper-case levels).
    [GeneratedRegex(@"PHP (Fatal|Parse|Catchable fatal|Recoverable fatal) error|PHP Fatal|Uncaught |\[(error|crit|alert|emerg)\]|:(error|crit|alert|emerg)\]|\.(ERROR|CRITICAL|ALERT|EMERGENCY):|\[(Error|Critical)\]|\b(FATAL|ERROR|CRITICAL|SEVERE)\b")]
    private static partial Regex ErrorTagRx();

    [GeneratedRegex(@"PHP Warning|\[warn\]|:warn\]|\.WARNING:|\[Warning\]|\bWARN(ING)?\b")]
    private static partial Regex WarningTagRx();

    [GeneratedRegex(@"PHP (Notice|Deprecated|Strict Standards)|\[(notice|info|debug)\]|:(notice|info|debug)\]|\.(NOTICE|INFO|DEBUG):|\b(NOTICE|INFO|DEBUG|DEPRECATED)\b")]
    private static partial Regex NoticeTagRx();

    // Loose words, used only when no tag is present.
    [GeneratedRegex(@"(?i)\b(error|failed|failure|denied|refused|exception)\b")]
    private static partial Regex ErrorWordRx();

    [GeneratedRegex(@"(?i)\bwarn(ing)?\b")]
    private static partial Regex WarningWordRx();

    [GeneratedRegex(@"(?i)\b(notice|deprecated)\b")]
    private static partial Regex NoticeWordRx();

    /// <summary>Lines that continue the previous entry: stack frames, "thrown in", indented text.</summary>
    [GeneratedRegex(@"^(\s+\S|#\d+ |Stack trace:|PHP Stack trace:|PHP\s+\d+\. |\s*thrown in |\s*at |Next |\}|\.\.\.)")]
    private static partial Regex ContinuationRx();

    [GeneratedRegex(@"^(\[[^\]]*\d{1,2}:\d{2}:\d{2}[^\]]*\]|\d{4}[-/]\d{2}[-/]\d{2}[T ][\d:.,]+(Z|[+-]\d{2}:?\d{2})?|[A-Z][a-z]{2}\s+\d+\s+\d{2}:\d{2}:\d{2}(\s+\S+)?|\d{2}-[A-Za-z]{3}-\d{4} \d{2}:\d{2}:\d{2}( \w+)?)\s*")]
    private static partial Regex TimestampRx();

    [GeneratedRegex(@"\[pid \d+(:tid \d+)?\]|\[client [^\]]+\]|\bclient: \S+|\b\d{1,3}(\.\d{1,3}){3}(:\d+)?\b|\b0x[0-9a-fA-F]+\b|\b\d{4,}\b|\[\d+\]|\bpid[ =]\d+")]
    private static partial Regex NoiseRx();

    public static LogLevel LevelOf(string line)
    {
        if (ErrorTagRx().IsMatch(line)) return LogLevel.Error;
        if (WarningTagRx().IsMatch(line)) return LogLevel.Warning;
        if (NoticeTagRx().IsMatch(line)) return LogLevel.Notice;
        if (ErrorWordRx().IsMatch(line)) return LogLevel.Error;
        if (WarningWordRx().IsMatch(line)) return LogLevel.Warning;
        if (NoticeWordRx().IsMatch(line)) return LogLevel.Notice;
        return LogLevel.Other;
    }

    public static string TimestampOf(string line)
    {
        var m = TimestampRx().Match(line);
        return m.Success ? m.Groups[1].Value.Trim('[', ']') : "";
    }

    /// <summary>The message with timestamp, pids, IPs and long numbers removed, so repeats compare equal.</summary>
    public static string Normalize(string line)
    {
        var s = TimestampRx().Replace(line, "", 1);
        s = NoiseRx().Replace(s, "…");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 400 ? s[..400] : s;
    }

    public static IReadOnlyList<LogEntry> Parse(string text)
    {
        var entries = new List<LogEntry>();
        string? head = null;
        var body = new List<string>();

        void Flush()
        {
            if (head is null) return;
            entries.Add(new LogEntry(LevelOf(head), body.Count == 0 ? head : head + "\n" + string.Join("\n", body), Normalize(head)));
            body.Clear();
        }

        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) continue;
            if (head is not null && ContinuationRx().IsMatch(line) && body.Count < 200) { body.Add(line); continue; }
            Flush();
            head = line;
        }
        Flush();
        return entries;
    }

    public static IReadOnlyList<LogGroup> Group(IEnumerable<LogEntry> entries)
        => entries
            .GroupBy(e => e.Key)
            .Select(g =>
            {
                var first = g.First();
                return new LogGroup(g.Max(e => e.Level), g.Key, g.Count(),
                    TimestampOf(first.Text), TimestampOf(g.Last().Text), g.Key);
            })
            .OrderByDescending(g => g.Level).ThenByDescending(g => g.Count)
            .ToList();
}
