using SshManager.Core.Remote;

namespace SshManager.Core.Tests;

public class AdminScriptTests
{
    public static TheoryData<string, string> LinuxScripts => new()
    {
        { "services", ServicesProbe.LinuxScript },
        { "updates", UpdatesProbe.LinuxScript },
        { "health", HealthProbe.LinuxScript },
    };

    [Theory]
    [MemberData(nameof(LinuxScripts))]
    public void Linux_scripts_are_valid_sh(string name, string script)
    {
        if (LocalShell.GitSh is not { } sh) return;
        var (exit, error) = LocalShell.SyntaxCheck(sh, script);
        Assert.True(exit == 0, $"{name}: {error}");
    }

    [Fact]
    public void Privilege_check_never_runs_sudo()
        => Assert.DoesNotContain("sudo -", ServicesProbe.PrivilegeLinux); // sudo -n/-l can alert admins for non-sudoers

    [Fact]
    public void Windows_services_and_health_run_locally()
    {
        if (!OperatingSystem.IsWindows()) return;
        var services = ServicesProbe.Parse(LocalShell.RunWindowsProbe(ServicesProbe.WindowsScript));
        Assert.Equal("windows", services.Init);
        Assert.Contains(services.Services, s => s.Name.Equals("EventLog", StringComparison.OrdinalIgnoreCase) && s.IsRunning);

        var health = HealthProbe.Parse(LocalShell.RunWindowsProbe(HealthProbe.WindowsScript));
        Assert.NotNull(health.Uptime);
        Assert.True(health.MemTotalKb > 0);
        Assert.NotNull(health.DiskMaxPercent);
    }
}

public class ServicesTests
{
    private const string Output = """
        SUDO=1
        SUDO_GROUP=1
        INIT=systemd
        UF=nginx.service|enabled
        UF=php8.2-fpm.service|enabled
        UF=cups.service|disabled
        UF=apt-daily.service|static
        SVC=nginx.service|active|running|A high performance web server and a reverse proxy server
        SVC=php8.2-fpm.service|failed|failed|The PHP 8.2 FastCGI Process Manager
        SVC=cups.service|inactive|dead|CUPS Scheduler
        SVC=apt-daily.service|inactive|dead|Daily apt download activities
        SVC=ssh.service|active|running|OpenBSD Secure Shell server
        """;

    [Fact]
    public void Failed_then_important_services_come_first()
    {
        var r = ServicesProbe.Parse(Output);
        Assert.Equal("systemd", r.Init);
        Assert.Equal(["php8.2-fpm", "nginx", "ssh", "apt-daily", "cups"], r.Services.Select(s => s.DisplayName));
        Assert.True(r.Services[0].IsFailed);
        Assert.Equal("Starts at boot", r.Services[1].StartupText);
        Assert.Equal("Stopped", r.Services.Single(s => s.DisplayName == "cups").StateText);
        Assert.True(r.Privilege is { IsRoot: false, CanAdminister: true, InSudoGroup: true });
    }

    [Fact]
    public void Commands_use_sudo_unless_root_and_quote_names()
    {
        var nginx = ServicesProbe.Parse(Output).Services.Single(s => s.DisplayName == "nginx");
        Assert.StartsWith("sudo systemctl restart 'nginx.service' && ", ServicesProbe.LinuxCommand(nginx, ServiceAction.Restart, isRoot: false));
        Assert.StartsWith("systemctl stop 'nginx.service'", ServicesProbe.LinuxCommand(nginx, ServiceAction.Stop, isRoot: true));
        Assert.StartsWith("powershell -NoProfile -EncodedCommand ", ServicesProbe.WindowsCommand(nginx, ServiceAction.Start));
    }

    [Fact]
    public void Unusual_names_are_refused()
    {
        var evil = new ServiceInfo("x; rm -rf ~", "active", "running", "", "");
        Assert.Throws<ArgumentException>(() => ServicesProbe.LinuxCommand(evil, ServiceAction.Restart, false));
        Assert.True(ServicesProbe.IsSafeName("getty@tty1.service"));
    }
}

public class UpdatesTests
{
    [Fact]
    public void Apt_updates_parse_with_security_flag()
    {
        var r = UpdatesProbe.Parse("""
            SUDO=1
            REBOOT=1
            PM=apt
            LISTS=1765000000
            APT=openssl/jammy-updates,jammy-security 3.0.2-0ubuntu1.15 amd64 [upgradable from: 3.0.2-0ubuntu1.14]
            APT=nano/jammy-updates 6.2-1ubuntu0.1 amd64 [upgradable from: 6.2-1]
            """);
        Assert.Equal("apt", r.Manager);
        Assert.True(r.RebootRequired);
        Assert.NotNull(r.ListRefreshed);
        Assert.Equal(2, r.Updates.Count);
        var ssl = r.Updates[0];
        Assert.Equal(("openssl", true), (ssl.Name, ssl.Security));
        Assert.Equal("3.0.2-0ubuntu1.14 → 3.0.2-0ubuntu1.15", ssl.VersionText);
        Assert.Equal(1, r.SecurityCount);

        Assert.Equal("sudo apt-get update && sudo apt-get upgrade", UpdatesProbe.InstallCommand(r));
        Assert.Equal("sudo apt-get install --only-upgrade 'nano'", UpdatesProbe.InstallCommand(r, "nano"));
        Assert.DoesNotContain("-y", UpdatesProbe.InstallCommand(r)); // the user confirms in the terminal
    }

    [Fact]
    public void Dnf_updates_take_security_from_updateinfo()
    {
        var r = UpdatesProbe.Parse("""
            ROOT=1
            PM=dnf
            RC=100
            RPM=
            RPM=openssl.x86_64                 1:1.1.1k-12.el8_9           baseos
            RPM=vim-minimal.x86_64             2:8.0.1763-19.el8_6.4       baseos
            RPM=Obsoleting Packages
            SEC=RHSA-2024:1234 Important/Sec. openssl-1:1.1.1k-12.el8_9.x86_64
            """);
        Assert.Equal(2, r.Updates.Count);
        Assert.True(r.Updates.Single(u => u.Name == "openssl").Security);
        Assert.False(r.Updates.Single(u => u.Name == "vim-minimal").Security);
        Assert.Null(r.Problem);
        Assert.Equal("dnf upgrade --security", UpdatesProbe.InstallCommand(r, securityOnly: true)); // root: no sudo
        Assert.Equal("dnf makecache", UpdatesProbe.RefreshCommand(r));
    }

    [Fact]
    public void Shared_hosting_can_view_but_not_install()
    {
        // No root, no sudo (e.g. cPanel account): yum cache unreadable.
        var r = UpdatesProbe.Parse("PM=yum\nRC=1\n");
        Assert.NotNull(r.Problem);
        Assert.False(r.CanInstall);
        Assert.Null(UpdatesProbe.InstallCommand(r));
        Assert.Null(UpdatesProbe.RefreshCommand(r));
    }

    [Fact]
    public void Package_names_are_validated()
    {
        var r = UpdatesProbe.Parse("ROOT=1\nPM=apt\n");
        Assert.Throws<ArgumentException>(() => UpdatesProbe.InstallCommand(r, "x;reboot"));
        Assert.Equal("apt-get install --only-upgrade 'libstdc++6'", UpdatesProbe.InstallCommand(r, "libstdc++6"));
    }

    [Fact]
    public void Windows_and_apk_lists_parse()
    {
        var w = UpdatesProbe.Parse("ROOT=1\nPM=windows\nWU=2026-12 Cumulative Update for Windows 11|KB5050001|1\nWU=Defender definitions|KB2267602|0\n");
        Assert.Equal(2, w.Updates.Count);
        Assert.Equal(1, w.SecurityCount);
        Assert.False(w.CanInstall); // Windows Update cannot install over SSH

        var a = UpdatesProbe.Parse("PM=apk\nAPK=musl-1.2.4-r3 x86_64 {musl} (MIT) [upgradable from: musl-1.2.4-r2]\n");
        Assert.Equal(("musl", "1.2.4-r2", "1.2.4-r3"), (a.Updates[0].Name, a.Updates[0].Current, a.Updates[0].Available));
    }
}

public class HealthTests
{
    [Fact]
    public void Linux_health_parses_and_flags_problems()
    {
        var h = HealthProbe.Parse("""
            UP=3725000.12
            LOAD=9.50
            CPUS=4
            MEM=8000000|400000
            DISK=96|/var
            FAILED=2
            FAILEDNAME=php-fpm.service
            FAILEDNAME=mysqld.service
            PM=apt
            APT=openssl/jammy-security 3.0.2-0ubuntu1.15 amd64 [upgradable from: 3.0.2-0ubuntu1.14]
            """);
        Assert.Equal(43, (int)h.Uptime!.Value.TotalDays);
        Assert.Equal(237.5, h.LoadPercent!.Value, 1);
        Assert.Equal(95, (int)h.MemUsedPercent!.Value);
        Assert.Equal(HealthLevel.Critical, h.Level);
        var texts = h.Issues.Select(i => i.Text).ToList();
        Assert.Contains("Disk /var is 96% full", texts);
        Assert.Contains("2 failed services: php-fpm, mysqld", texts);
        Assert.Contains("1 security update", texts);
    }

    [Fact]
    public void Healthy_host_has_no_issues()
    {
        var h = HealthProbe.Parse("UP=100\nLOAD=0.2\nCPUS=8\nMEM=16000000|12000000\nDISK=40|/\nFAILED=0\nPM=apt\n");
        Assert.Empty(h.Issues);
        Assert.Equal(HealthLevel.Ok, h.Level);
    }
}
