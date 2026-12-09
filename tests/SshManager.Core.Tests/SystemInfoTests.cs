using System.Text;
using SshManager.Core.Remote;
using SshManager.Core.State;

namespace SshManager.Core.Tests;

public class SystemInfoTests
{
    private const string LinuxOutput =
        "Welcome to Ubuntu! *** System restart required ***\n" + // MOTD noise is ignored
        "OS_FAMILY=Linux\n" +
        "HOSTNAME=web01\n" +
        "OS=Ubuntu 22.04.4 LTS\n" +
        "KERNEL=5.15.0-105-generic\n" +
        "ARCH=x86_64\n" +
        "UPTIME_S=93784\n" +
        "IP=10.0.0.5 172.17.0.1 \n" +
        "CPU=Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz\n" +
        "CORES=4\n" +
        "LOADAVG=0.42 0.30 0.25\n" +
        "MEM_TOTAL_KB=8000000\n" +
        "MEM_AVAIL_KB=2000000\n" +
        "MEM_FREE_KB=500000\n" +
        "SWAP_TOTAL_KB=1048576\n" +
        "SWAP_FREE_KB=524288\n" +
        "DISK=/|100000000|95000000|5000000|/dev/sda1\n" +
        "DISK=/var/lib/docker|100000000|95000000|5000000|/dev/sda1\n" + // bind mount of the same device
        "DISK=/data|200000000|50000000|150000000|/dev/sdb1\n";

    [Fact]
    public void Linux_output_parses_into_figures()
    {
        var info = SystemInfo.Parse(LinuxOutput);
        Assert.NotNull(info);
        Assert.Equal(DeviceType.Linux, info.DeviceType);
        Assert.Equal("web01", info.Hostname);
        Assert.Equal("Ubuntu 22.04.4 LTS", info.Os);
        Assert.Equal("1 d 2 h", info.UptimeText);
        Assert.Equal(4, info.Cores);
        Assert.Equal("Load average (1, 5, 15 min)", info.LoadLabel);
        Assert.Equal("0.42 0.30 0.25", info.LoadText);
        Assert.Equal(75, info.MemUsedPercent);
        Assert.Equal(50, info.SwapUsedPercent);

        Assert.Equal(2, info.Disks.Count);
        Assert.True(info.Disks[0].IsCritical);
        Assert.Equal(95, info.Disks[0].UsedPercent);
        Assert.False(info.Disks[1].IsWarning);
    }

    [Fact]
    public void Windows_output_uses_cpu_percent_and_drive_letters()
    {
        var info = SystemInfo.Parse(
            "OS_FAMILY=Windows\r\nHOSTNAME=SRV\r\nOS=Microsoft Windows Server 2022 Standard\r\nCPU_PCT=37\r\nCORES=8\r\n" +
            "MEM_TOTAL_KB=16777216\r\nMEM_AVAIL_KB=8388608\r\nDISK=C:|104857600|52428800|52428800|System\r\n");
        Assert.NotNull(info);
        Assert.Equal(DeviceType.Windows, info.DeviceType);
        Assert.Equal("CPU usage", info.LoadLabel);
        Assert.Equal("37%", info.LoadText);
        Assert.Equal("8.0 GB / 16.0 GB", info.MemHeadline);
        Assert.False(info.HasSwap);
        var disk = Assert.Single(info.Disks);
        Assert.Equal("C:", disk.Mount);
        Assert.Equal("50.0 GB used of 100 GB · 50.0 GB free", disk.Text);
    }

    [Fact]
    public void Missing_mem_available_falls_back_to_mem_free()
    {
        var info = SystemInfo.Parse("OS_FAMILY=Linux\nMEM_TOTAL_KB=1000\nMEM_FREE_KB=250\n");
        Assert.Equal(250, info!.MemAvailableKb);
    }

    [Fact]
    public void Output_without_the_marker_is_not_system_info()
    {
        Assert.Null(SystemInfo.Parse("'sh' is not recognized as an internal or external command"));
        Assert.Null(SystemInfo.Parse(""));
    }

    [Theory]
    [InlineData(512, "512 KB")]
    [InlineData(1536, "1.5 MB")]
    [InlineData(1048576, "1.0 GB")]
    [InlineData(500L * 1024 * 1024, "500 GB")]
    public void Sizes_are_human_readable(long kb, string expected) => Assert.Equal(expected, SystemInfo.FormatKb(kb));

    [Fact]
    public void Windows_command_is_the_encoded_script()
    {
        var cmd = SystemProbe.WindowsCommand();
        Assert.Equal("-EncodedCommand", cmd[^2]);
        Assert.Equal(SystemProbe.WindowsScript, Encoding.Unicode.GetString(Convert.FromBase64String(cmd[^1])));
    }

    [Fact]
    public void Windows_script_runs_locally_and_parses()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in SystemProbe.WindowsCommand().Skip(1)) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();

        var info = SystemInfo.Parse(output);
        Assert.NotNull(info);
        Assert.Equal(Environment.MachineName, info.Hostname, ignoreCase: true);
        Assert.True(info.MemTotalKb > 0);
        Assert.NotEmpty(info.Disks);
        Assert.True(info.Cores >= 1);
    }

    [Fact]
    public void Device_type_is_stored_per_alias_and_follows_renames()
    {
        var state = new AppState();
        Assert.Equal(DeviceType.Any, state.GetDeviceType("web"));
        state.SetDeviceType("web", DeviceType.Linux);
        Assert.Equal(DeviceType.Linux, state.GetDeviceType("WEB"));
        state.RenameAlias("web", "web-prod");
        Assert.Equal(DeviceType.Linux, state.GetDeviceType("web-prod"));
        state.SetDeviceType("web-prod", DeviceType.Any);
        Assert.Empty(state.DeviceTypes);
    }
}
