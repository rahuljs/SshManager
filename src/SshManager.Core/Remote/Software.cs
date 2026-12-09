using System.Globalization;
using System.Text.RegularExpressions;
using SshManager.Core.Tools;

namespace SshManager.Core.Remote;

public enum EolStatus { Supported, EndingSoon, EndOfLife }

public sealed record EolInfo(EolStatus Status, string Text);

public sealed record SoftwareItem(string Category, string Name, string Version, string Location, string Raw)
{
    public EolInfo? Eol { get; init; }
    public string VersionText => Version.Length > 0 ? Version : "installed";
}

public sealed record SoftwareReport(
    IReadOnlyList<SoftwareItem> Items,
    IReadOnlyList<string> PhpExtensions,
    IReadOnlyList<string> Packages,
    string PackageSource);

public static class SoftwareCategories
{
    public const string WebServer = "Web server";
    public const string Runtime = "Runtime";
    public const string Database = "Database";
    public const string Framework = "Framework / CMS";
    public const string PackageManager = "Package manager";
    public const string Tools = "Dev & ops tools";
    public const string Applications = "Applications";

    public static readonly string[] Order = [WebServer, Runtime, Database, Framework, PackageManager, Tools, Applications];
}

/// <summary>Detects installed software by type with read-only version commands and file reads.</summary>
public static partial class SoftwareProbe
{
    public const string LinuxScript = """
        sw() { c="$1"; n="$2"; shift 2; command -v "$1" >/dev/null 2>&1 || return 0; p=$(command -v "$1"); o=$("$@" 2>&1 | head -n 3 | tr '\n|' '  '); echo "SW=$c|$n|$o|$p"; }
        sw "Web server" nginx nginx -v
        sw "Web server" Apache httpd -v
        sw "Web server" Apache apache2 -v
        sw "Web server" LiteSpeed lshttpd -v
        [ -x /usr/local/lsws/bin/lshttpd ] && echo "SW=Web server|LiteSpeed|$(/usr/local/lsws/bin/lshttpd -v 2>&1 | head -n1 | tr '|' ' ')|/usr/local/lsws/bin/lshttpd"
        sw "Web server" Caddy caddy version
        sw "Web server" Tomcat catalina.sh version
        sw Runtime PHP php -v
        for p in /opt/cpanel/ea-php*/root/usr/bin/php /opt/alt/php*/usr/bin/php /usr/bin/php[0-9]*; do
          [ -x "$p" ] && echo "SW=Runtime|PHP|$("$p" -v 2>/dev/null | head -n1 | tr '|' ' ')|$p"
        done
        sw Runtime Node.js node -v
        sw Runtime Python python3 --version
        sw Runtime "Python 2" python2 --version
        sw Runtime Ruby ruby -v
        sw Runtime Perl perl -e 'print $^V'
        sw Runtime Java java -version
        sw Runtime Go go version
        sw Runtime .NET dotnet --version
        sw Database MySQL mysql --version
        sw Database "MySQL server" mysqld --version
        sw Database PostgreSQL psql --version
        sw Database Redis redis-server --version
        sw Database MongoDB mongod --version
        sw Database SQLite sqlite3 --version
        sw Database Memcached memcached -V
        sw "Package manager" Composer composer --version --no-ansi --no-interaction
        sw "Package manager" npm npm -v
        sw "Package manager" Yarn yarn -v
        sw "Package manager" pnpm pnpm -v
        sw "Package manager" pip pip3 --version
        sw "Package manager" RubyGems gem -v
        sw "Dev & ops tools" Git git --version
        sw "Dev & ops tools" WP-CLI wp --version --allow-root
        sw "Dev & ops tools" Docker docker --version
        sw "Dev & ops tools" certbot certbot --version
        sw "Dev & ops tools" ImageMagick convert -version
        sw "Dev & ops tools" FFmpeg ffmpeg -version
        sw "Dev & ops tools" OpenSSL openssl version
        sw "Dev & ops tools" curl curl --version
        sw "Dev & ops tools" rsync rsync --version
        sw "Dev & ops tools" tmux tmux -V
        sw "Dev & ops tools" Supervisor supervisord -v
        command -v php >/dev/null 2>&1 && echo "PHPEXT=$(php -m 2>/dev/null | grep -v '^\[' | grep -v '^$' | tr '\n' ' ')"
        find "$HOME" /var/www -maxdepth 5 \( -name node_modules -o -name vendor -o -name .git -o -name .cache -o -name mail \) -prune -o -type f \
          \( -path '*/wp-includes/version.php' -o -name artisan -o -path '*/core/lib/Drupal.php' -o -path '*/libraries/src/Version.php' -o -name composer.json -o -name package.json \) \
          -print 2>/dev/null | head -n 300 | while IFS= read -r f; do
          d=$(dirname "$f")
          case "$f" in
            */wp-includes/version.php) echo "APP=WordPress|$(sed -n "s/^\$wp_version *= *'\(.*\)';.*/\1/p" "$f" | head -n1)|$(dirname "$d")" ;;
            */artisan) echo "APP=Laravel|$(sed -n "s/.*const VERSION = '\(.*\)';.*/\1/p" "$d/vendor/laravel/framework/src/Illuminate/Foundation/Application.php" 2>/dev/null | head -n1)|$d" ;;
            */core/lib/Drupal.php) echo "APP=Drupal|$(sed -n "s/.*const VERSION = '\(.*\)';.*/\1/p" "$f" | head -n1)|$(dirname "$(dirname "$d")")" ;;
            */libraries/src/Version.php) echo "APP=Joomla|$(grep -E '(MAJOR|MINOR|PATCH)_VERSION *=' "$f" | grep -oE '[0-9]+' | head -n3 | paste -sd. -)|$(dirname "$(dirname "$d")")" ;;
            */composer.json) grep -oE '"(laravel/framework|symfony/framework-bundle|codeigniter4/framework|cakephp/cakephp|yiisoft/yii2|slim/slim|laminas/laminas-mvc)" *: *"[^"]*"' "$f" | while IFS= read -r m; do echo "PKG=$m|$d"; done ;;
            */package.json) grep -oE '"(next|react|vue|nuxt|@angular/core|express|@nestjs/core|svelte|gatsby|vite)" *: *"[^"]*"' "$f" | while IFS= read -r m; do echo "PKG=$m|$d"; done ;;
          esac
        done
        if command -v dpkg-query >/dev/null 2>&1; then echo "PKGLIST=dpkg"; dpkg-query -W -f='P=${Package} ${Version}\n' 2>/dev/null
        elif command -v rpm >/dev/null 2>&1; then echo "PKGLIST=rpm"; rpm -qa --qf 'P=%{NAME} %{VERSION}\n' 2>/dev/null | sort
        elif command -v apk >/dev/null 2>&1; then echo "PKGLIST=apk"; apk info -v 2>/dev/null | sed 's/^/P=/'
        fi
        """;

    public const string WindowsScript = """
        function sw($c, $n, $exe, $a) {
          $cmd = Get-Command $exe -CommandType Application | Select-Object -First 1
          if ($cmd) { $o = ((& $cmd.Source @a 2>&1 | Select-Object -First 3) -join ' ') -replace '\|', ' '; "SW=$c|$n|$o|$($cmd.Source)" }
        }
        sw 'Web server' 'nginx' 'nginx' @('-v')
        sw 'Web server' 'Apache' 'httpd' @('-v')
        sw 'Runtime' 'PHP' 'php' @('-v')
        sw 'Runtime' 'Node.js' 'node' @('-v')
        sw 'Runtime' 'Python' 'python' @('--version')
        sw 'Runtime' 'Java' 'java' @('-version')
        sw 'Runtime' '.NET' 'dotnet' @('--version')
        sw 'Database' 'MySQL' 'mysql' @('--version')
        sw 'Database' 'PostgreSQL' 'psql' @('--version')
        sw 'Package manager' 'Composer' 'composer' @('--version', '--no-ansi')
        sw 'Package manager' 'npm' 'npm' @('-v')
        sw 'Dev & ops tools' 'Git' 'git' @('--version')
        sw 'Dev & ops tools' 'Docker' 'docker' @('--version')
        sw 'Dev & ops tools' 'OpenSSH' 'ssh' @('-V')
        $iis = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\InetStp'
        if ($iis) { "SW=Web server|IIS|IIS $($iis.MajorVersion).$($iis.MinorVersion)|$env:windir\System32\inetsrv" }
        if (Get-Command php -CommandType Application) { "PHPEXT=$(((php -m) | Where-Object { $_ -and $_ -notmatch '^\[' }) -join ' ')" }
        'PKGLIST=Installed programs'
        # Read keys one by one: one malformed value would make Get-ItemProperty drop the whole batch.
        & {
          foreach ($root in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall') {
            Get-ChildItem $root | ForEach-Object {
              $n = $_.GetValue('DisplayName')
              if ($n -and -not $_.GetValue('SystemComponent')) { "REG=$($n -replace '\|', ' ')|$($_.GetValue('DisplayVersion'))|$("$($_.GetValue('Publisher'))" -replace '\|', ' ')" }
            }
          }
        } | Sort-Object -Unique
        """;

    public static async Task<(SoftwareReport? Report, string? Error)> FetchAsync(
        OpenSshCli cli, string alias, string? configPath, DeviceType type, CancellationToken ct = default)
    {
        var run = await RemoteShell.RunAsync(cli, alias, configPath, type, LinuxScript, WindowsScript, TimeSpan.FromSeconds(120), ct);
        return run.Ok ? (Parse(run.Output, DateTime.Today), null) : (null, run.Error);
    }

    [GeneratedRegex(@"(\d+\.\d+(?:\.\d+)?(?:\.\d+)?)")]
    private static partial Regex VersionRx();

    [GeneratedRegex(@"(\d+\.\d+\.\d+)-MariaDB", RegexOptions.IgnoreCase)]
    private static partial Regex MariaDbRx();

    [GeneratedRegex(@"^""([^""]+)""\s*:\s*""([^""]*)""$")]
    private static partial Regex PackageRx();

    private static readonly Dictionary<string, string> FrameworkNames = new()
    {
        ["laravel/framework"] = "Laravel", ["symfony/framework-bundle"] = "Symfony", ["codeigniter4/framework"] = "CodeIgniter",
        ["cakephp/cakephp"] = "CakePHP", ["yiisoft/yii2"] = "Yii", ["slim/slim"] = "Slim", ["laminas/laminas-mvc"] = "Laminas",
        ["next"] = "Next.js", ["react"] = "React", ["vue"] = "Vue", ["nuxt"] = "Nuxt", ["@angular/core"] = "Angular",
        ["express"] = "Express", ["@nestjs/core"] = "NestJS", ["svelte"] = "Svelte", ["gatsby"] = "Gatsby", ["vite"] = "Vite",
    };

    public static string ExtractVersion(string raw)
    {
        var maria = MariaDbRx().Match(raw);
        if (maria.Success) return maria.Groups[1].Value;
        var m = VersionRx().Match(raw);
        return m.Success ? m.Groups[1].Value : "";
    }

    public static SoftwareReport Parse(string output, DateTime today)
    {
        var items = new List<SoftwareItem>();
        var extensions = new List<string>();
        var packages = new List<string>();
        string packageSource = "";

        foreach (var line0 in output.Split('\n'))
        {
            var line = line0.TrimEnd('\r');
            if (line.StartsWith("SW="))
            {
                var p = line[3..].Split('|');
                if (p.Length < 3) continue;
                var raw = p[2].Trim();
                if (raw.Length == 0 || raw.Contains("command not found", StringComparison.OrdinalIgnoreCase)) continue;
                var name = p[1];
                if (name.StartsWith("MySQL", StringComparison.Ordinal) && raw.Contains("MariaDB", StringComparison.OrdinalIgnoreCase))
                    name = name.Replace("MySQL", "MariaDB");
                items.Add(new SoftwareItem(p[0], name, ExtractVersion(raw), p.Length > 3 ? p[3].Trim() : "", raw));
            }
            else if (line.StartsWith("APP="))
            {
                var p = line[4..].Split('|', 3);
                if (p.Length == 3) items.Add(new SoftwareItem(SoftwareCategories.Framework, p[0], p[1].Trim(), p[2], ""));
            }
            else if (line.StartsWith("PKG="))
            {
                int bar = line.LastIndexOf('|');
                if (bar < 0) continue;
                var m = PackageRx().Match(line[4..bar]);
                if (!m.Success || !FrameworkNames.TryGetValue(m.Groups[1].Value, out var name)) continue;
                items.Add(new SoftwareItem(SoftwareCategories.Framework, name, m.Groups[2].Value.TrimStart('^', '~', '>', '=', '<', ' ', 'v'),
                    line[(bar + 1)..], m.Groups[1].Value + " " + m.Groups[2].Value));
            }
            else if (line.StartsWith("PHPEXT="))
            {
                extensions.AddRange(line[7..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            else if (line.StartsWith("PKGLIST="))
            {
                packageSource = line[8..].Trim();
            }
            else if (line.StartsWith("P="))
            {
                packages.Add(line[2..].Trim());
            }
            else if (line.StartsWith("REG="))
            {
                var p = line[4..].Split('|');
                if (p.Length < 2) continue;
                var label = p[0].Trim() + (p[1].Trim().Length > 0 ? " " + p[1].Trim() : "");
                packages.Add(label);
                if (ClassifyProgram(p[0]) is { } category)
                    items.Add(new SoftwareItem(category, p[0].Trim(), p[1].Trim(), p.Length > 2 ? p[2].Trim() : "", label));
            }
        }

        var unique = items
            // An exact version (artisan, version.php) wins over a composer/package.json constraint for the same folder.
            .GroupBy(i => (i.Category, i.Name, i.Category == SoftwareCategories.Framework ? i.Location : i.Version))
            .Select(g => g.OrderBy(i => i.Raw.Length).First())
            .Select(i => i with { Eol = EolTable.Check(i.Name, i.Version, today) })
            .OrderBy(i => Array.IndexOf(SoftwareCategories.Order, i.Category))
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(i => i.Version, VersionComparer.Instance)
            .ToList();

        return new SoftwareReport(unique, extensions.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ToList(),
            packages, packageSource);
    }

    private static string? ClassifyProgram(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("iis") && n.Contains("express") || n.Contains("apache") || n.Contains("nginx") || n.Contains("xampp")) return SoftwareCategories.WebServer;
        if (n.Contains("mysql") || n.Contains("mariadb") || n.Contains("postgresql") || n.Contains("sql server") && !n.Contains("management")
            || n.Contains("mongodb") || n.Contains("redis")) return SoftwareCategories.Database;
        if (n.StartsWith("php ") || n.StartsWith("node.js") || n.StartsWith("python ") || n.Contains("java(tm)") || n.Contains("jdk")
            || n.Contains("openjdk") || n.StartsWith("microsoft .net") || n.StartsWith("microsoft asp.net core")) return SoftwareCategories.Runtime;
        if (n.StartsWith("git") || n.StartsWith("docker") || n.Contains("openssl") || n.StartsWith("composer")) return SoftwareCategories.Tools;
        return null;
    }
}

/// <summary>Compares dotted versions numerically ("8.10" &gt; "8.9").</summary>
public sealed class VersionComparer : IComparer<string>
{
    public static readonly VersionComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        var a = (x ?? "").Split('.');
        var b = (y ?? "").Split('.');
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int ai = i < a.Length && int.TryParse(a[i], out var va) ? va : 0;
            int bi = i < b.Length && int.TryParse(b[i], out var vb) ? vb : 0;
            if (ai != bi) return ai.CompareTo(bi);
        }
        return 0;
    }
}

/// <summary>
/// Security-support end dates of common runtimes (built into the app; approximate, check the vendor for exact dates).
/// Keys are "major" or "major.minor" depending on how the project numbers its releases.
/// </summary>
public static class EolTable
{
    private static readonly Dictionary<string, (bool MajorMinor, (string Key, string Date)[] Releases)> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PHP"] = (true, [("7.4", "2022-11-28"), ("8.0", "2023-11-26"), ("8.1", "2025-12-31"), ("8.2", "2026-12-31"), ("8.3", "2027-12-31"), ("8.4", "2028-12-31"), ("8.5", "2029-12-31")]),
        ["Node.js"] = (false, [("16", "2023-09-11"), ("18", "2025-04-30"), ("20", "2026-04-30"), ("22", "2027-04-30"), ("24", "2028-04-30")]),
        ["Python"] = (true, [("3.8", "2024-10-07"), ("3.9", "2025-10-31"), ("3.10", "2026-10-31"), ("3.11", "2027-10-31"), ("3.12", "2028-10-31"), ("3.13", "2029-10-31"), ("3.14", "2030-10-31")]),
        ["MySQL"] = (true, [("5.7", "2023-10-31"), ("8.0", "2026-04-30"), ("8.4", "2032-04-30")]),
        ["MariaDB"] = (true, [("10.4", "2024-06-18"), ("10.5", "2025-06-24"), ("10.6", "2026-07-06"), ("10.11", "2028-02-16"), ("11.4", "2029-05-29"), ("11.8", "2030-06-04")]),
        ["PostgreSQL"] = (false, [("12", "2024-11-21"), ("13", "2025-11-13"), ("14", "2026-11-12"), ("15", "2027-11-11"), ("16", "2028-11-09"), ("17", "2029-11-08")]),
        ["Laravel"] = (false, [("9", "2024-02-06"), ("10", "2025-02-04"), ("11", "2026-03-12"), ("12", "2027-02-24")]),
    };

    public static EolInfo? Check(string name, string version, DateTime today)
    {
        if (name.Equals("Python 2", StringComparison.OrdinalIgnoreCase))
            return new EolInfo(EolStatus.EndOfLife, "Python 2 ended in Jan 2020");

        var baseName = name.Replace(" server", "", StringComparison.OrdinalIgnoreCase);
        if (!Table.TryGetValue(baseName, out var entry) || version.Length == 0) return null;

        var parts = version.Split('.');
        var key = entry.MajorMinor && parts.Length >= 2 ? parts[0] + "." + parts[1] : parts[0];
        var releases = entry.Releases;

        var hit = releases.FirstOrDefault(r => r.Key == key);
        if (hit.Key is null)
        {
            // Older than everything in the table → long unsupported; newer → nothing to say.
            return VersionComparer.Instance.Compare(key, releases[0].Key) < 0
                ? new EolInfo(EolStatus.EndOfLife, $"{baseName} {key} is long past end of life")
                : null;
        }

        var end = DateTime.Parse(hit.Date, CultureInfo.InvariantCulture);
        if (end < today) return new EolInfo(EolStatus.EndOfLife, $"Security support ended {end:MMM yyyy}");
        if (end < today.AddMonths(6)) return new EolInfo(EolStatus.EndingSoon, $"Support ends {end:MMM yyyy}");
        return new EolInfo(EolStatus.Supported, $"Supported until {end:MMM yyyy}");
    }
}
