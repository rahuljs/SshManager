using System.Text.RegularExpressions;

namespace SshManager.Core.Remote;

public sealed record PendingUpdate(string Name, string Current, string Available, bool Security, string Source)
{
    public string VersionText => Current.Length > 0 ? $"{Current} → {Available}" : Available;
}

public sealed record UpdatesReport(
    string Manager,                       // apt, dnf, yum, zypper, apk, windows, none
    IReadOnlyList<PendingUpdate> Updates,
    bool RebootRequired,
    DateTime? ListRefreshed,              // when the package lists were last downloaded (Linux)
    string? Problem,                      // why the check is incomplete, if it is
    Privilege Privilege)
{
    public int SecurityCount => Updates.Count(u => u.Security);
    public bool CanInstall => Privilege.CanAdminister && Manager is "apt" or "dnf" or "yum" or "zypper" or "apk";
}

/// <summary>
/// Read-only check for pending OS updates (uses the package cache; never refreshes or installs),
/// plus the commands the Update buttons run in a visible terminal (sudo password and the
/// package manager's own "continue? [y/N]" confirmation stay with the user).
/// </summary>
public static partial class UpdatesProbe
{
    public const string LinuxScript = ServicesProbe.PrivilegeLinux + "\n" + """
        [ -f /var/run/reboot-required ] && echo "REBOOT=1"
        if command -v apt-get >/dev/null 2>&1; then
          echo "PM=apt"
          stat -c 'LISTS=%Y' /var/lib/apt/lists 2>/dev/null
          apt list --upgradable 2>/dev/null | grep 'upgradable from' | sed 's/^/APT=/'
        elif command -v dnf >/dev/null 2>&1 || command -v yum >/dev/null 2>&1; then
          pm=yum; command -v dnf >/dev/null 2>&1 && pm=dnf
          echo "PM=$pm"
          for d in /var/cache/dnf /var/cache/yum; do [ -d "$d" ] && stat -c 'LISTS=%Y' "$d" 2>/dev/null && break; done
          out=$($pm -C -q check-update 2>/dev/null); echo "RC=$?"
          printf '%s\n' "$out" | sed -n '/^Obsoleting/q;p' | sed 's/^/RPM=/'
          $pm -C -q updateinfo list security 2>/dev/null | sed 's/^/SEC=/'
          if command -v needs-restarting >/dev/null 2>&1; then needs-restarting -r >/dev/null 2>&1; [ $? = 1 ] && echo "REBOOT=1"; fi
        elif command -v zypper >/dev/null 2>&1; then
          echo "PM=zypper"
          zypper -q --no-refresh --non-interactive list-updates 2>/dev/null | sed 's/^/ZYP=/'
          zypper -q --no-refresh --non-interactive list-patches --category security 2>/dev/null | sed 's/^/ZSEC=/'
        elif command -v apk >/dev/null 2>&1; then
          echo "PM=apk"
          apk -u list 2>/dev/null | sed 's/^/APK=/'
        else
          echo "PM=none"
        fi
        """;

    /// <summary>Windows Update search (read-only). Installing needs a local session, so the app only lists them.</summary>
    public const string WindowsScript = ServicesProbe.PrivilegeWindows + "\r\n" + """
        'PM=windows'
        if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') { 'REBOOT=1' }
        try {
          $searcher = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
          $result = $searcher.Search('IsInstalled=0 and IsHidden=0 and Type=''Software''')
          foreach ($u in $result.Updates) {
            $kb = ($u.KBArticleIDs | ForEach-Object { "KB$_" }) -join ' '
            $sec = if ($u.MsrcSeverity -or ($u.Categories | Where-Object { $_.Name -eq 'Security Updates' })) { 1 } else { 0 }
            "WU=$($u.Title -replace '\|', ' ')|$kb|$sec"
          }
        } catch { "WUERR=$($_.Exception.Message -replace '[\r\n]+', ' ')" }
        """;

    // openssl/jammy-updates,jammy-security 3.0.2-0ubuntu1.15 amd64 [upgradable from: 3.0.2-0ubuntu1.14]
    [GeneratedRegex(@"^(?<name>[^/\s]+)/(?<repo>\S+)\s+(?<new>\S+)\s+\S+\s+\[upgradable from:\s*(?<old>[^\]]+)\]")]
    private static partial Regex AptRx();

    // openssl.x86_64     1:1.1.1k-12.el8_9     baseos
    [GeneratedRegex(@"^(?<name>\S+)\.(?<arch>x86_64|noarch|i686|aarch64|ppc64le|s390x|armv7hl|src)\s+(?<new>\S+)\s+(?<repo>\S+)")]
    private static partial Regex RpmRx();

    // RHSA-2024:1234 Important/Sec. openssl-1:1.1.1k-12.el8_9.x86_64   (name = everything before -[epoch:]version)
    [GeneratedRegex(@"^\S+\s+\S+\s+(?<pkg>\S+?)-(?:\d+:)?\d[^-]*-[^-]+$")]
    private static partial Regex RpmSecRx();

    // musl-1.2.4-r3 x86_64 {musl} (MIT) [upgradable from: musl-1.2.4-r2]
    [GeneratedRegex(@"^(?<name>.+?)-(?<new>\d[^-\s]*-r\d+)\s.*\[upgradable from:\s*.+?-(?<old>\d[^-\s]*-r\d+)\]")]
    private static partial Regex ApkRx();

    public static UpdatesReport Parse(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n');
        string manager = "none";
        bool reboot = false;
        DateTime? refreshed = null;
        string? problem = null;
        var updates = new List<PendingUpdate>();
        var rpmSecurity = new HashSet<string>(StringComparer.Ordinal);
        var zypSecurity = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("PM=")) manager = line[3..].Trim();
            else if (line == "REBOOT=1") reboot = true;
            else if (line.StartsWith("LISTS=") && long.TryParse(line[6..], out var epoch) && epoch > 0)
                refreshed = DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime;
            else if (line.StartsWith("RC=") && line[3..].Trim() == "1")
                problem = "The package cache could not be read (it may be empty, or only root can read it). Use Refresh list to download it.";
            else if (line.StartsWith("WUERR="))
                problem = "Windows Update could not be searched over SSH: " + line[6..].Trim();
            else if (line.StartsWith("APT=") && AptRx().Match(line[4..]) is { Success: true } a)
                updates.Add(new PendingUpdate(a.Groups["name"].Value, a.Groups["old"].Value.Trim(), a.Groups["new"].Value,
                    a.Groups["repo"].Value.Contains("-security", StringComparison.Ordinal), a.Groups["repo"].Value));
            else if (line.StartsWith("RPM=") && RpmRx().Match(line[4..]) is { Success: true } r)
                updates.Add(new PendingUpdate(r.Groups["name"].Value, "", r.Groups["new"].Value, false, r.Groups["repo"].Value));
            else if (line.StartsWith("SEC=") && RpmSecRx().Match(line[4..].Trim()) is { Success: true } s)
                rpmSecurity.Add(s.Groups["pkg"].Value);
            else if (line.StartsWith("ZYP="))
            {
                // v | Repository | Name | Current Version | Available Version | Arch
                var p = line[4..].Split('|').Select(x => x.Trim()).ToArray();
                if (p.Length >= 6 && p[0] == "v")
                    updates.Add(new PendingUpdate(p[2], p[3], p[4], false, p[1]));
            }
            else if (line.StartsWith("ZSEC=") && line.Contains("| needed", StringComparison.OrdinalIgnoreCase)) zypSecurity = true;
            else if (line.StartsWith("APK=") && ApkRx().Match(line[4..]) is { Success: true } k)
                updates.Add(new PendingUpdate(k.Groups["name"].Value, k.Groups["old"].Value, k.Groups["new"].Value, false, "apk"));
            else if (line.StartsWith("WU="))
            {
                var p = line[3..].Split('|');
                if (p.Length >= 3) updates.Add(new PendingUpdate(p[0].Trim(), "", p[1].Trim(), p[2].Trim() == "1", "Windows Update"));
            }
        }

        if (rpmSecurity.Count > 0)
            updates = updates.Select(u => rpmSecurity.Contains(u.Name) ? u with { Security = true } : u).ToList();
        if (manager == "zypper" && zypSecurity && updates.Count > 0 && !updates.Any(u => u.Security))
            problem ??= "Security patches are pending (zypper lists them as patches, not per package).";
        if (manager == "none") problem = "This account cannot see a package manager (apt, dnf, yum, zypper, apk). On shared hosting (cPanel, CloudLinux) the system is hidden and your provider installs OS updates.";

        var sorted = updates.GroupBy(u => u.Name).Select(g => g.First())
            .OrderByDescending(u => u.Security).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new UpdatesReport(manager, sorted, reboot, refreshed, problem, Privilege.Parse(lines));
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9+._:\-]*$")]
    private static partial Regex SafePackage();

    /// <summary>
    /// The command an Update button runs. No "-y": the package manager shows what will change and asks.
    /// <paramref name="package"/> null = everything; <paramref name="securityOnly"/> where the manager supports it.
    /// </summary>
    public static string? InstallCommand(UpdatesReport report, string? package = null, bool securityOnly = false)
    {
        if (!report.CanInstall) return null;
        if (package is not null && !SafePackage().IsMatch(package)) throw new ArgumentException($"Unexpected package name: {package}");
        var sudo = report.Privilege.IsRoot ? "" : "sudo ";
        var pkg = package is null ? "" : " " + RemoteShell.ShQuote(package);
        return report.Manager switch
        {
            "apt" when package is not null => $"{sudo}apt-get install --only-upgrade{pkg}",
            "apt" => $"{sudo}apt-get update && {sudo}apt-get upgrade",
            "dnf" or "yum" when package is not null => $"{sudo}{report.Manager} upgrade{pkg}",
            "dnf" or "yum" when securityOnly => $"{sudo}{report.Manager} upgrade --security",
            "dnf" or "yum" => $"{sudo}{report.Manager} upgrade",
            "zypper" when package is not null => $"{sudo}zypper update{pkg}",
            "zypper" when securityOnly => $"{sudo}zypper patch --category security",
            "zypper" => $"{sudo}zypper update",
            "apk" when package is not null => $"{sudo}apk upgrade{pkg}",
            "apk" => $"{sudo}apk update && {sudo}apk upgrade -i",
            _ => null,
        };
    }

    public static bool SupportsSecurityOnly(UpdatesReport report) => report.Manager is "dnf" or "yum" or "zypper";

    /// <summary>Re-downloads the package lists so the count is current (changes nothing installed).</summary>
    public static string? RefreshCommand(UpdatesReport report)
    {
        if (!report.Privilege.CanAdminister) return null;
        var sudo = report.Privilege.IsRoot ? "" : "sudo ";
        return report.Manager switch
        {
            "apt" => $"{sudo}apt-get update",
            "dnf" or "yum" => $"{sudo}{report.Manager} makecache",
            "zypper" => $"{sudo}zypper refresh",
            "apk" => $"{sudo}apk update",
            _ => null,
        };
    }

    public static string RebootCommand(UpdatesReport report)
        => (report.Privilege.IsRoot ? "" : "sudo ") + "shutdown -r +1 'Rebooting after updates (SSH Manager)'";
}
