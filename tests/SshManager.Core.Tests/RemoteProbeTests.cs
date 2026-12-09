using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SshManager.Core.Remote;

namespace SshManager.Core.Tests;

/// <summary>Runs probe scripts on this PC exactly as the server would receive them.</summary>
internal static class LocalShell
{
    public static string RunWindowsProbe(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in RemoteShell.WindowsCommand().Skip(1)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(RemoteShell.WrapWindows(script));
        p.StandardInput.Close();
        var stderr = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        _ = stderr.Result;
        Assert.Contains("OS_FAMILY=Windows", output);
        return RemoteShell.AfterMarker(output);
    }

    public static string? GitSh => new[] { @"C:\Program Files\Git\bin\sh.exe", @"C:\Program Files\Git\usr\bin\sh.exe" }.FirstOrDefault(File.Exists);

    /// <summary>`sh -n`: parses the wrapped script without running anything.</summary>
    public static (int Exit, string Error) SyntaxCheck(string sh, string script)
    {
        var psi = new ProcessStartInfo(sh) { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-n");
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(RemoteShell.WrapLinux(script));
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, err);
    }
}

public class RemoteShellTests
{
    public static TheoryData<string, string> LinuxScripts => new()
    {
        { "system", SystemProbe.LinuxScript },
        { "ports", PortsProbe.LinuxScript },
        { "software", SoftwareProbe.LinuxScript },
        { "log discovery", LogProbe.DiscoverLinux },
        { "log read", LogProbe.ReadLinux("/home/u/public_html/it's here/error_log", 500) },
    };

    [Theory]
    [MemberData(nameof(LinuxScripts))]
    public void Linux_scripts_are_valid_sh(string name, string script)
    {
        if (LocalShell.GitSh is not { } sh) return; // no sh on this machine
        var (exit, error) = LocalShell.SyntaxCheck(sh, script);
        Assert.True(exit == 0, $"{name}: {error}");
    }

    [Fact]
    public void Linux_wrapper_detaches_stdin_and_prints_the_marker_first()
    {
        var wrapped = RemoteShell.WrapLinux("echo hi\r\n");
        Assert.StartsWith("probe_main() {\necho \"OS_FAMILY=$(uname -s)\"\necho hi\n}", wrapped);
        Assert.Contains("probe_main </dev/null", wrapped);
        Assert.DoesNotContain("\r", wrapped);
    }

    [Fact]
    public void Quoting_survives_quotes()
    {
        Assert.Equal("'it'\\''s'", RemoteShell.ShQuote("it's"));
        Assert.Equal("'it''s'", RemoteShell.PsQuote("it's"));
    }

    [Fact]
    public void Text_before_the_marker_is_dropped()
        => Assert.Equal("a\nb", RemoteShell.AfterMarker("Welcome!\nOS_FAMILY=Linux\na\nb"));
}

public class PortsTests
{
    [Fact]
    public void Ss_and_netstat_lines_merge_per_port()
    {
        var ports = PortsProbe.Parse(string.Join("\n",
            "PORT=tcp|0.0.0.0:22|users:((\"sshd\",pid=812,fd=3))",
            "PORT=tcp|[::]:22|users:((\"sshd\",pid=812,fd=4))",
            "PORT=tcp|127.0.0.1:3306|users:((\"mysqld\",pid=9,fd=20))",
            "PORT=tcp|*:6379|",
            "PORT=udp|127.0.0.53%lo:53|",
            "PORT=udp|0.0.0.0:51000|",
            "PORT=tcp6|:::80|1234/nginx: master"));

        var ssh = Assert.Single(ports, p => p.Port == 22);
        Assert.Equal("sshd", ssh.Process);
        Assert.Equal(Exposure.AllInterfaces, ssh.Exposure);
        Assert.Equal(["0.0.0.0", "::"], ssh.Addresses);

        var mysql = Assert.Single(ports, p => p.Port == 3306);
        Assert.Equal(Exposure.LocalOnly, mysql.Exposure);
        Assert.Null(mysql.Risk); // localhost only is fine

        Assert.NotNull(Assert.Single(ports, p => p.Port == 6379).Risk);
        Assert.Equal("nginx", Assert.Single(ports, p => p.Port == 80).Process);
        Assert.Equal("127.0.0.53", Assert.Single(ports, p => p.Protocol == "udp" && p.Port == 53).Addresses[0]);
        Assert.DoesNotContain(ports, p => p.Port == 51000); // ephemeral UDP
    }

    [Theory]
    [InlineData("0100007F:0CEA", "127.0.0.1", 3306)]
    [InlineData("00000000:0050", "0.0.0.0", 80)]
    [InlineData("00000000000000000000000000000000:0016", "::", 22)]
    [InlineData("00000000000000000000000001000000:0019", "::1", 25)]
    public void Proc_net_addresses_decode(string hex, string address, int port)
    {
        Assert.True(PortsProbe.TryDecodeProcNet(hex, out var a, out var p));
        Assert.Equal(address, a);
        Assert.Equal(port, p);
    }

    [Fact]
    public async Task Reachability_test_sees_open_and_closed_ports()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int open = ((IPEndPoint)listener.LocalEndpoint).Port;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int closed = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        try
        {
            var result = await PortsProbe.ReachableFromHereAsync("127.0.0.1", [open, closed]);
            Assert.True(result[open]);
            Assert.False(result[closed]);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Windows_ports_script_runs_locally()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ports = PortsProbe.Parse(LocalShell.RunWindowsProbe(PortsProbe.WindowsScript));
        Assert.Contains(ports, p => p.Protocol == "tcp"); // every Windows PC listens on something (e.g. 135)
    }
}

public class LogTests
{
    [Theory]
    [InlineData("[09-Dec-2026 10:00:00 UTC] PHP Fatal error:  Uncaught Error: Call to undefined function x() in /home/u/a.php:3", LogLevel.Error)]
    [InlineData("[09-Dec-2026 10:00:00 UTC] PHP Warning:  Undefined variable $x in /home/u/a.php on line 9", LogLevel.Warning)]
    [InlineData("[09-Dec-2026 10:00:00 UTC] PHP Deprecated:  Creation of dynamic property", LogLevel.Notice)]
    [InlineData("[Tue Dec 09 10:00:00.123 2026] [php:error] [pid 123] [client 1.2.3.4:5] script not found", LogLevel.Error)]
    [InlineData("2026/12/09 10:00:00 [warn] 77#77: an upstream response is buffered", LogLevel.Warning)]
    [InlineData("[2026-12-09 10:00:00] production.ERROR: SQLSTATE[HY000] warning text", LogLevel.Error)]
    [InlineData("2026-12-09 10:00:00 [Warning] Service Control Manager: something", LogLevel.Warning)]
    [InlineData("Dec  9 10:00:00 host sshd[1]: Accepted publickey for u", LogLevel.Other)]
    public void Severity_is_detected(string line, LogLevel level) => Assert.Equal(level, LogAnalyzer.LevelOf(line));

    [Fact]
    public void Stack_traces_fold_into_their_error_and_repeats_group()
    {
        var text = string.Join("\n",
            "[09-Dec-2026 10:00:00 UTC] PHP Fatal error:  Uncaught Exception: boom in /home/u/a.php:3",
            "Stack trace:",
            "#0 /home/u/index.php(10): run()",
            "#1 {main}",
            "  thrown in /home/u/a.php on line 3",
            "[09-Dec-2026 10:05:00 UTC] PHP Warning:  Undefined variable $x in /home/u/b.php on line 9",
            "[09-Dec-2026 11:00:00 UTC] PHP Warning:  Undefined variable $x in /home/u/b.php on line 9",
            "[09-Dec-2026 11:30:00 UTC] PHP Warning:  Undefined variable $x in /home/u/b.php on line 9");

        var entries = LogAnalyzer.Parse(text);
        Assert.Equal(4, entries.Count);
        Assert.Contains("#1 {main}", entries[0].Text);

        var groups = LogAnalyzer.Group(entries);
        Assert.Equal(2, groups.Count);
        Assert.Equal(LogLevel.Error, groups[0].Level); // errors first
        var warning = groups[1];
        Assert.Equal(3, warning.Count);
        Assert.Equal("09-Dec-2026 10:05:00 UTC", warning.FirstSeen);
        Assert.Equal("09-Dec-2026 11:30:00 UTC", warning.LastSeen);
    }

    [Fact]
    public void Normalizing_removes_times_ips_and_pids()
        => Assert.Equal(
            LogAnalyzer.Normalize("[Tue Dec 09 10:00:00 2026] [error] [pid 5] [client 1.2.3.4:80] File does not exist"),
            LogAnalyzer.Normalize("[Wed Dec 10 11:11:11 2026] [error] [pid 99] [client 5.6.7.8:443] File does not exist"));

    [Fact]
    public void Discovery_lists_newest_first_and_unreadable_last()
    {
        var files = LogProbe.ParseDiscovery(string.Join("\n",
            "LOG=2048|1765000000|/home/u/public_html/error_log",
            "NOREAD=/var/log/messages",
            "LOG=10|1765100000|/home/u/public_html/blog/wp-content/debug.log"));
        Assert.Equal("debug.log", files[0].Name);
        Assert.Equal("WordPress", files[0].Kind);
        Assert.Equal("PHP", files[1].Kind);
        Assert.False(files[2].Readable);
        Assert.Equal("/home/u/public_html", files[1].Folder);
    }

    [Fact]
    public void Windows_log_discovery_runs_locally()
    {
        if (!OperatingSystem.IsWindows()) return;
        var files = LogProbe.ParseDiscovery(LocalShell.RunWindowsProbe(LogProbe.DiscoverWindows));
        Assert.Contains(files, f => f.Path == "eventlog:Application");
        var events = LocalShell.RunWindowsProbe(LogProbe.ReadWindows("eventlog:Application", 20));
        Assert.All(LogAnalyzer.Parse(events), e => Assert.NotEqual(LogLevel.Other, e.Level)); // only errors/warnings requested
    }
}

public class SoftwareTests
{
    private static readonly DateTime Today = new(2026, 12, 9);

    private const string Output =
        "SW=Web server|nginx|nginx version: nginx/1.24.0 |/usr/sbin/nginx\n" +
        "SW=Runtime|PHP|PHP 8.1.27 (cli) (built: Dec 21 2023) |/usr/bin/php\n" +
        "SW=Runtime|PHP|PHP 8.3.4 (cli) |/opt/cpanel/ea-php83/root/usr/bin/php\n" +
        "SW=Runtime|PHP|PHP 8.2.15 (cli) |/opt/cpanel/ea-php82/root/usr/bin/php\n" +
        "SW=Runtime|Node.js|v18.19.0 |/usr/bin/node\n" +
        "SW=Database|MySQL|mysql  Ver 15.1 Distrib 10.6.16-MariaDB, for Linux |/usr/bin/mysql\n" +
        "SW=Dev & ops tools|Git|git version 2.43.0 |/usr/bin/git\n" +
        "SW=Dev & ops tools|Docker|sh: docker: command not found |\n" +
        "APP=WordPress|6.4.2|/home/u/public_html\n" +
        "APP=Laravel|10.48.4|/home/u/api\n" +
        "PKG=\"laravel/framework\": \"^10.10\"|/home/u/api\n" +
        "PKG=\"react\": \"^18.2.0\"|/home/u/app\n" +
        "PHPEXT=Core curl json mbstring \n" +
        "PKGLIST=rpm\nP=bash 4.4.20\nP=openssl 1.1.1k\n";

    [Fact]
    public void Output_is_grouped_by_type_with_versions()
    {
        var report = SoftwareProbe.Parse(Output, Today);

        Assert.Equal("1.24.0", Assert.Single(report.Items, i => i.Name == "nginx").Version);
        var maria = Assert.Single(report.Items, i => i.Name == "MariaDB");
        Assert.Equal(SoftwareCategories.Database, maria.Category);
        Assert.Equal("10.6.16", maria.Version);

        var laravel = Assert.Single(report.Items, i => i.Name == "Laravel"); // exact version beats composer constraint
        Assert.Equal("10.48.4", laravel.Version);
        Assert.Equal("18.2.0", Assert.Single(report.Items, i => i.Name == "React").Version);
        Assert.Equal(SoftwareCategories.Framework, Assert.Single(report.Items, i => i.Name == "WordPress").Category);

        Assert.DoesNotContain(report.Items, i => i.Name == "Docker");
        Assert.Equal(["Core", "curl", "json", "mbstring"], report.PhpExtensions);
        Assert.Equal("rpm", report.PackageSource);
        Assert.Equal(2, report.Packages.Count);

        // Category order, then newest version first.
        Assert.Equal(SoftwareCategories.WebServer, report.Items[0].Category);
        Assert.Equal(["8.3.4", "8.2.15", "8.1.27"], report.Items.Where(i => i.Name == "PHP").Select(i => i.Version));
    }

    [Fact]
    public void End_of_life_is_flagged()
    {
        var report = SoftwareProbe.Parse(Output, Today);
        EolStatus? Status(string name, string version) => report.Items.Single(i => i.Name == name && i.Version == version).Eol?.Status;

        Assert.Equal(EolStatus.EndOfLife, Status("PHP", "8.1.27"));
        Assert.Equal(EolStatus.EndingSoon, Status("PHP", "8.2.15"));
        Assert.Equal(EolStatus.Supported, Status("PHP", "8.3.4"));
        Assert.Equal(EolStatus.EndOfLife, Status("Node.js", "18.19.0"));
        Assert.Equal(EolStatus.EndOfLife, Status("MariaDB", "10.6.16")); // 10.6 LTS ended Jul 2026
        Assert.Equal(EolStatus.EndOfLife, Status("Laravel", "10.48.4"));
        Assert.Null(Status("Git", "2.43.0"));

        Assert.Equal(EolStatus.EndOfLife, EolTable.Check("PHP", "5.6.40", Today)!.Status);
        Assert.Null(EolTable.Check("PHP", "9.0.0", Today)); // newer than the table: no claim
    }

    [Fact]
    public void Windows_software_script_runs_locally()
    {
        if (!OperatingSystem.IsWindows()) return;
        var report = SoftwareProbe.Parse(LocalShell.RunWindowsProbe(SoftwareProbe.WindowsScript), DateTime.Today);
        Assert.Equal("Installed programs", report.PackageSource);
        Assert.NotEmpty(report.Packages);
        Assert.Contains(report.Items, i => i.Name == "OpenSSH" || i.Name == "Git");
    }
}
