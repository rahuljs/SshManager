using System.Text;
using System.Text.RegularExpressions;

namespace SshManager.Core.Remote;

public enum ServiceAction { Start, Stop, Restart }

public sealed record ServiceInfo(string Name, string Active, string Sub, string Description, string Startup)
{
    public string DisplayName => Name.EndsWith(".service", StringComparison.Ordinal) ? Name[..^8] : Name;
    public bool IsRunning => Active == "active" && Sub is "running" or "listening" or "exited" or "active";
    public bool IsFailed => Active == "failed";
    public bool IsImportant => ServicesProbe.IsImportant(Name);
    public string StateText => IsFailed ? "Failed" : Sub switch
    {
        "running" => "Running",
        "exited" => "Ran once (exited)",
        "dead" or "stopped" => "Stopped",
        "" => Active,
        _ => char.ToUpperInvariant(Sub[0]) + Sub[1..],
    };
    public string StartupText => Startup switch
    {
        "enabled" or "auto" => "Starts at boot",
        "disabled" => "Disabled",
        "masked" => "Masked",
        "static" or "indirect" or "generated" => "Started by others",
        "manual" => "Manual",
        "" => "",
        _ => Startup,
    };
}

public sealed record ServicesReport(string Init, IReadOnlyList<ServiceInfo> Services, Privilege Privilege);

/// <summary>What the login can do: root/admin runs directly; sudo-group members get a terminal for the password.</summary>
public sealed record Privilege(bool IsRoot, bool HasSudo, bool InSudoGroup)
{
    public bool CanAdminister => IsRoot || HasSudo;
    public string Explain => IsRoot ? "Logged in as root/administrator — actions run directly."
        : InSudoGroup ? "Actions run with sudo in a terminal, where you type your password."
        : HasSudo ? "Actions use sudo in a terminal; your account may not be allowed to use it."
        : "This account has no root or sudo — it can view but not change services or install updates (on shared hosting your provider does this).";

    public static Privilege Parse(IEnumerable<string> lines)
    {
        var set = lines.Select(l => l.Trim()).ToHashSet();
        return new Privilege(set.Contains("ROOT=1"), set.Contains("SUDO=1"), set.Contains("SUDO_GROUP=1"));
    }
}

/// <summary>Lists services (systemd or Windows) read-only, and builds the commands for start/stop/restart.</summary>
public static partial class ServicesProbe
{
    /// <summary>
    /// Privilege check without invoking sudo: running "sudo -n" as a non-sudoer can email an "incident" to the admins.
    /// </summary>
    public const string PrivilegeLinux = """
        [ "$(id -u)" = 0 ] && echo "ROOT=1"
        command -v sudo >/dev/null 2>&1 && echo "SUDO=1"
        id -nG 2>/dev/null | tr ' ' '\n' | grep -qxE 'sudo|wheel|admin' && echo "SUDO_GROUP=1"
        """;

    public const string PrivilegeWindows = """
        if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { 'ROOT=1' }
        """;

    public const string LinuxScript = PrivilegeLinux + "\n" + """
        if command -v systemctl >/dev/null 2>&1 && systemctl list-units --type=service --no-legend --no-pager >/dev/null 2>&1; then
          echo "INIT=systemd"
          systemctl list-unit-files --type=service --no-legend --no-pager 2>/dev/null | awk '{print "UF="$1"|"$2}'
          systemctl list-units --type=service --all --no-legend --no-pager --plain 2>/dev/null | awk '{d=""; for(i=5;i<=NF;i++) d=d (i>5?" ":"") $i; print "SVC="$1"|"$3"|"$4"|"d}'
        elif command -v service >/dev/null 2>&1; then
          echo "INIT=sysv"
          service --status-all 2>/dev/null | awk '{s=($2=="+")?"running":"dead"; a=($2=="+")?"active":"inactive"; print "SVC="$4"|"a"|"s"|"}'
        else
          echo "INIT=none"
        fi
        """;

    public const string WindowsScript = PrivilegeWindows + "\r\n" + """
        'INIT=windows'
        Get-CimInstance Win32_Service | ForEach-Object {
          $active = if ($_.State -eq 'Running') { 'active' } else { 'inactive' }
          "SVC=$($_.Name)|$active|$($_.State.ToLower())|$($_.DisplayName -replace '\|', ' ')"
          "UF=$($_.Name)|$($_.StartMode.ToLower())"
        }
        """;

    [GeneratedRegex(@"^[A-Za-z0-9@._:\-]+$")]
    private static partial Regex SafeName();

    [GeneratedRegex(@"nginx|apache|httpd|lsws|litespeed|php|fpm|mysql|mariadb|postgres|redis|memcache|mongo|sshd|ssh\.service|docker|containerd|cron|crond|postfix|exim|dovecot|named|bind|firewalld|ufw|fail2ban|imunify|cpanel|lfd|csf|supervisor|pm2|W3SVC|MSSQL|WinRM", RegexOptions.IgnoreCase)]
    private static partial Regex ImportantRx();

    public static bool IsImportant(string name) => ImportantRx().IsMatch(name);

    public static bool IsSafeName(string name) => SafeName().IsMatch(name);

    public static ServicesReport Parse(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n');
        var startup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var services = new List<ServiceInfo>();
        string init = "none";

        foreach (var line in lines)
        {
            if (line.StartsWith("INIT=")) init = line[5..].Trim();
            else if (line.StartsWith("UF="))
            {
                var p = line[3..].Split('|');
                if (p.Length == 2) startup[p[0].Trim()] = p[1].Trim();
            }
            else if (line.StartsWith("SVC="))
            {
                var p = line[4..].Split('|', 4);
                if (p.Length < 3 || p[0].Trim().Length == 0) continue;
                services.Add(new ServiceInfo(p[0].Trim(), p[1].Trim(), p[2].Trim(), p.Length > 3 ? p[3].Trim() : "", ""));
            }
        }

        var merged = services
            .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .Select(s => s with { Startup = startup.GetValueOrDefault(s.Name, "") })
            // Failed first, then the services that matter for web hosting, then by name.
            .OrderByDescending(s => s.IsFailed).ThenByDescending(s => s.IsImportant).ThenByDescending(s => s.IsRunning)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ServicesReport(init, merged, Privilege.Parse(lines));
    }

    /// <summary>Linux command for an action (sudo prefix unless root). Names are validated, then single-quoted.</summary>
    public static string LinuxCommand(ServiceInfo service, ServiceAction action, bool isRoot)
    {
        if (!IsSafeName(service.Name)) throw new ArgumentException($"Unexpected service name: {service.Name}");
        var verb = action.ToString().ToLowerInvariant();
        var quoted = RemoteShell.ShQuote(service.Name);
        var cmd = $"systemctl {verb} {quoted} && systemctl status --no-pager --lines=5 {quoted}";
        return isRoot ? cmd : $"sudo systemctl {verb} {quoted} && systemctl status --no-pager --lines=5 {quoted}";
    }

    /// <summary>Windows: an encoded PowerShell command (needs an administrator login).</summary>
    public static string WindowsCommand(ServiceInfo service, ServiceAction action)
    {
        if (!IsSafeName(service.Name)) throw new ArgumentException($"Unexpected service name: {service.Name}");
        var verb = action switch { ServiceAction.Start => "Start-Service", ServiceAction.Stop => "Stop-Service -Force", _ => "Restart-Service -Force" };
        var script = $"{verb} -Name {RemoteShell.PsQuote(service.Name)} -ErrorAction Stop; Get-Service -Name {RemoteShell.PsQuote(service.Name)} | Format-Table -AutoSize Status, Name, DisplayName";
        return "powershell -NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }
}
