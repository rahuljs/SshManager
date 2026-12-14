using System.Text;
using System.Text.RegularExpressions;

namespace SshManager.Core.Remote;

/// <summary>A website (or any project folder) on a server. Kinds: git, wordpress, laravel, node, composer.</summary>
public sealed class SiteEntry
{
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public List<string> Kinds { get; set; } = new();
    /// <summary>Where it was found: cpanel, nginx, apache, iis, dir, or manual.</summary>
    public string Source { get; set; } = "manual";
    /// <summary>Owner of the folder on the server (for "log in as the site's owner").</summary>
    public string Owner { get; set; } = "";
    /// <summary>Other domains served from the same folder (parked / alias domains).</summary>
    public List<string> Aliases { get; set; } = new();

    public string AliasesText => Aliases.Count == 0 ? "" : "also " + string.Join(", ", Aliases);

    public string KindsText => Kinds.Count == 0 ? Source : string.Join(" · ", Kinds);
}

/// <summary>A command the user saved for a host. Stored in state.json, never in the ssh config.</summary>
public sealed class SavedCommand
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>Folder it runs in ("" = the login's home folder).</summary>
    public string Folder { get; set; } = "";
    /// <summary>Show a confirmation with the full command before running.</summary>
    public bool AskFirst { get; set; }
    /// <summary>Run in a visible terminal (for sudo passwords, prompts, top, nano...).</summary>
    public bool InTerminal { get; set; }
}

public sealed record CommandSuggestion(string Label, string Command, bool Risky = false);

/// <summary>Builds the remote side of "run this command in this folder" without any quoting surprises.</summary>
public static partial class CommandScript
{
    /// <summary>
    /// Script text: change to the folder (stop if it is missing), then the user's command exactly as typed.
    /// </summary>
    public static string Body(string folder, string command, bool windows)
    {
        command = command.Replace("\r\n", "\n").Trim();
        if (windows)
        {
            var sb = new StringBuilder("$ProgressPreference = 'SilentlyContinue'\n");
            if (folder.Length > 0) sb.Append($"Set-Location -LiteralPath {RemoteShell.PsQuote(folder)} -ErrorAction Stop\n");
            sb.Append(command).Append('\n');
            sb.Append("if ($LASTEXITCODE) { exit $LASTEXITCODE }\n");
            return sb.ToString().Replace("\n", "\r\n");
        }
        var cd = folder.Length == 0 ? "" : $"cd -- {ShFolder(folder)} || exit 97\n";
        return cd + command + "\n";
    }

    /// <summary>~ and ~/x stay unquoted so the remote shell expands them; everything else is single-quoted.</summary>
    public static string ShFolder(string folder)
        => folder == "~" ? "~" : folder.StartsWith("~/", StringComparison.Ordinal) ? "~/" + RemoteShell.ShQuote(folder[2..]) : RemoteShell.ShQuote(folder);

    /// <summary>
    /// The single ssh command argument. The script travels base64-encoded (only A–Z a–z 0–9 + / =), so quotes,
    /// $, %, newlines and pipes in the user's command reach bash untouched — also through cmd.exe for terminals.
    /// bash reads it via process substitution, so the command's own stdin stays free (the terminal, or /dev/null).
    /// </summary>
    public static string RemoteCommand(string folder, string command, bool windows, bool inApp)
    {
        var body = Body(folder, command, windows);
        if (windows)
            return "powershell -NoProfile " + (inApp ? "-NonInteractive " : "") + "-EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(
                inApp ? "& {\r\n" + body + "} 2>&1 | Out-String -Stream -Width 220\r\nexit $LASTEXITCODE" : body));
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(body));
        return inApp
            ? $"bash -c 'bash <(echo {b64} | base64 -d) </dev/null 2>&1'"
            : $"bash -c 'bash <(echo {b64} | base64 -d)'";
    }

    /// <summary>
    /// Interactive login that starts in <paramref name="folder"/>: change folder (or say it is missing and stay home),
    /// then replace the script with the user's normal login shell. For <c>ssh -t</c>; null when no folder is set.
    /// </summary>
    public static string? ConnectCommand(string? folder, bool windows)
    {
        folder = folder?.Trim() ?? "";
        if (folder.Length == 0 || folder == "~") return null;
        if (windows)
            return "powershell -NoLogo -NoExit -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(
                $"Set-Location -LiteralPath {RemoteShell.PsQuote(folder)} -ErrorAction SilentlyContinue; if (-not $?) {{ Write-Warning 'SSH Manager: start folder not found, staying in the home folder.' }}"));
        var body = $"cd -- {ShFolder(folder)} 2>/dev/null || echo \"SSH Manager: start folder {folder.Replace("\"", "")} not found - staying in the home folder.\"\n" +
                   "exec \"${SHELL:-/bin/bash}\" -l\n";
        return $"bash -c 'bash <(echo {Convert.ToBase64String(Encoding.UTF8.GetBytes(body))} | base64 -d)'";
    }

    /// <summary>
    /// Value for an ssh config <c>RemoteCommand</c> that opens a login shell in <paramref name="folder"/>
    /// (or stays home with a note if it is missing). % is doubled because ssh expands %-tokens in RemoteCommand.
    /// </summary>
    public static string ShellEntryCommand(string folder)
    {
        folder = folder.Trim();
        var shown = folder.Replace("'", "");
        return ($"cd -- {ShFolder(folder)} 2>/dev/null || echo 'SSH Manager: {shown} not found - staying in the home folder'; exec $SHELL -l")
            .Replace("%", "%%");
    }

    /// <summary>Host alias for the terminal entry: webapp + /home/webapp/www → webapp-www.</summary>
    public static string ShellEntryAlias(string alias, string folder)
    {
        var last = folder.Replace('\\', '/').TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "shell";
        if (last == "~" || last.Length == 0) last = "shell";
        return SitesProbe.AliasFor(alias + "-" + last);
    }

    [GeneratedRegex(@"\brm\s+-[a-zA-Z]*[rf]|\breboot\b|\bshutdown\b|\bpoweroff\b|\bhalt\b|\bmkfs|\bdd\s+if=|\bdrop\s+(database|table)\b|\btruncate\b|\bmigrate:(fresh|reset|refresh)\b|\bchmod\s+-R\s+777|\bchown\s+-R|>\s*/dev/sd|\bkill(all)?\s+-9|\bgit\s+(reset\s+--hard|clean\s+-[a-z]*f|push\s+(-f|--force))|Remove-Item.*-Recurse|Stop-Computer|Restart-Computer|Format-Volume", RegexOptions.IgnoreCase)]
    private static partial Regex RiskyRx();

    /// <summary>Commands that delete, reboot or overwrite: always confirmed before running.</summary>
    public static bool LooksRisky(string command) => RiskyRx().IsMatch(command);

    /// <summary>Commands that need a person (passwords, editors, full-screen tools): suggested to run in a terminal.</summary>
    public static bool NeedsTerminal(string command)
        => Regex.IsMatch(command, @"(^|[;&|]\s*)(sudo|su|passwd|top|htop|nano|vi|vim|less|more|mysql|psql|ssh|tail\s+-f|watch|journalctl\s+-f)\b", RegexOptions.IgnoreCase);
}

public static class CommandTemplates
{
    public static IReadOnlyList<CommandSuggestion> For(IReadOnlyCollection<string> kinds, bool windows)
    {
        var list = new List<CommandSuggestion>();
        if (windows)
        {
            list.Add(new("Files here", "Get-ChildItem | Select-Object Mode, LastWriteTime, Length, Name"));
            list.Add(new("Folder size", "\"{0:N1} MB\" -f ((Get-ChildItem -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)"));
            if (kinds.Contains("git")) { list.Add(new("Git status", "git status -sb")); list.Add(new("Git pull", "git pull --ff-only")); }
            return list;
        }
        if (kinds.Contains("git"))
        {
            list.Add(new("Git status", "git status -sb"));
            list.Add(new("Git pull", "git pull --ff-only"));
            list.Add(new("Last commits", "git log --oneline -10"));
        }
        if (kinds.Contains("laravel"))
        {
            list.Add(new("Clear Laravel caches", "php artisan optimize:clear"));
            list.Add(new("Cache config/routes", "php artisan optimize"));
            list.Add(new("Run migrations", "php artisan migrate --force", Risky: true));
            list.Add(new("Laravel log (last 50)", "tail -n 50 storage/logs/laravel.log"));
        }
        if (kinds.Contains("wordpress"))
        {
            list.Add(new("WordPress version", "grep \"wp_version =\" wp-includes/version.php"));
            list.Add(new("WP plugins (wp-cli)", "wp plugin list"));
            list.Add(new("WP flush cache (wp-cli)", "wp cache flush"));
        }
        if (kinds.Contains("composer")) list.Add(new("Composer install", "composer install --no-dev --optimize-autoloader"));
        if (kinds.Contains("node")) list.Add(new("npm build", "npm ci && npm run build"));
        list.Add(new("Folder size", "du -sh . 2>/dev/null"));
        list.Add(new("Changed in last hour", "find . -type f -mmin -60 -not -path './.git/*' 2>/dev/null | head -50"));
        list.Add(new("Biggest folders", "du -h --max-depth=1 . 2>/dev/null | sort -rh | head -15"));
        list.Add(new("Owner & permissions", "ls -la"));
        return list;
    }
}

/// <summary>Finds websites on a server from web-server configs and the usual hosting folders. Read-only.</summary>
public static class SitesProbe
{
    public const string LinuxScript = """
emit() {
  d="${2%/}"; [ -n "$d" ] && [ -d "$d" ] || return 0
  case "$d" in */public|*/web|*/pub) p="${d%/*}"; if [ -f "$p/artisan" ] || [ -f "$p/composer.json" ] || [ -d "$p/.git" ]; then d="$p"; fi;; esac
  k=""
  [ -d "$d/.git" ] && k="$k,git"
  { [ -f "$d/wp-config.php" ] || [ -f "$d/wp-load.php" ]; } && k="$k,wordpress"
  [ -f "$d/artisan" ] && k="$k,laravel"
  [ -f "$d/composer.json" ] && k="$k,composer"
  [ -f "$d/package.json" ] && k="$k,node"
  o="$(stat -c %U "$d" 2>/dev/null)"
  printf 'SITE\t%s\t%s\t%s\t%s\t%s\n' "$1" "$d" "${k#,}" "$3" "$o"
}
T="$(printf '\t')"
# cPanel: every domain with its document root (main, addon, sub; parked domains share a folder and lose the tie)
if [ -r /etc/userdatadomains ]; then
  awk -F'==' '{split($1,a,": "); t=$3; p=(t=="main"?1:t=="addon"?2:t=="sub"?3:4); print p"\t"a[1]"\t"$5}' /etc/userdatadomains | sort -n -k1,1 |
  while IFS="$T" read -r p n r; do emit "$n" "$r" cpanel; done
fi
for f in /etc/nginx/sites-enabled/* /etc/nginx/conf.d/*.conf /etc/nginx/conf.d/users/*.conf /etc/nginx/vhosts/*.conf; do
  [ -r "$f" ] || continue
  awk '{gsub(/[;"]/,"")} $1=="server_name"{n=$2} $1=="root"{r=$2} n!="" && r!="" && n!="_" {print n"\t"r; n="";r=""}' "$f"
done | while IFS="$T" read -r n r; do emit "$n" "$r" nginx; done
for f in /etc/apache2/sites-enabled/* /etc/httpd/conf.d/*.conf /etc/httpd/sites-enabled/*; do
  [ -r "$f" ] || continue
  awk '$1=="ServerName"{n=$2} $1=="DocumentRoot"{r=$2; gsub(/"/,"",r)} n!="" && r!="" {print n"\t"r; n="";r=""}' "$f"
done | while IFS="$T" read -r n r; do emit "$n" "$r" apache; done
for d in /var/www/* /var/www/vhosts/*/httpdocs /home/*/public_html /home/*/domains/*/public_html /home/*/htdocs/* /srv/www/* /srv/http/* /usr/share/nginx/html "$HOME/public_html" "$HOME"/domains/*/public_html "$HOME/www" "$HOME"/htdocs/*; do
  case "$d" in /var/www/vhosts|/var/www/cgi-bin|*'*'*) continue;; esac
  [ -d "$d" ] && emit "" "$d" dir
done
""";

    public const string WindowsScript = """
try {
  Import-Module WebAdministration -ErrorAction Stop
  Get-Website | ForEach-Object { "SITE`t$($_.Name)`t$([Environment]::ExpandEnvironmentVariables($_.PhysicalPath))`t`tiis" }
} catch { }
foreach ($d in @("$env:SystemDrive\inetpub\wwwroot")) { if (Test-Path $d) { "SITE`t`t$d`t`tdir" } }
""";

    /// <summary>One entry per folder; a name from the web-server config beats a folder name.</summary>
    public static List<SiteEntry> Parse(string output)
    {
        var byFolder = new Dictionary<string, SiteEntry>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var parts = raw.TrimEnd('\r').Split('\t');
            if (parts.Length < 5 || parts[0] != "SITE" || parts[2].Length == 0) continue;
            var folder = parts[2];
            var kinds = parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            var name = parts[1].Length > 0 ? parts[1] : NameFromFolder(folder);
            var owner = parts.Length > 5 ? parts[5].Trim() : "";
            if (byFolder.TryGetValue(folder, out var existing))
            {
                if (existing.Source == "dir" && parts[4] != "dir") { existing.Name = name; existing.Source = parts[4]; }
                // Extra domains only from exact sources (cPanel's domain list, IIS); nginx/Apache name/root pairing is a best guess.
                else if (parts[1].Length > 0 && parts[4] is "cpanel" or "iis" && !name.Equals(existing.Name, StringComparison.OrdinalIgnoreCase)
                         && !existing.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase))
                    existing.Aliases.Add(name);
                continue;
            }
            byFolder[folder] = new SiteEntry { Name = name, Folder = folder, Kinds = kinds, Source = parts[4], Owner = owner };
        }
        return byFolder.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A valid ssh Host alias from a site name: "shop.example.com" stays, spaces and wildcards become "-".</summary>
    public static string AliasFor(string siteName)
    {
        var s = new string(siteName.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '-').ToArray()).Trim('-', '.');
        while (s.Contains("--")) s = s.Replace("--", "-");
        return s.Length == 0 ? "site" : s;
    }

    /// <summary>/home/u/domains/shop.example/public_html → shop.example; /var/www/blog → blog.</summary>
    public static string NameFromFolder(string folder)
    {
        var parts = folder.Replace('\\', '/').TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return folder;
        var last = parts[^1];
        if (parts.Length >= 2 && last is "public_html" or "httpdocs" or "htdocs" or "www" or "public" or "html" or "wwwroot")
            return parts[^2];
        return last;
    }
}
