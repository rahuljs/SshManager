using System.Globalization;
using System.Text;
using SshManager.Core.Tools;

namespace SshManager.Core.Remote;

/// <summary>What kind of machine a host is. Any = detect on first use.</summary>
public enum DeviceType { Any, Linux, Windows }

public sealed record DiskUsage(string Mount, long TotalKb, long UsedKb, long FreeKb, string Device)
{
    public double UsedPercent => TotalKb <= 0 ? 0 : Math.Round(UsedKb * 100.0 / TotalKb, 1);
    public bool IsCritical => UsedPercent >= 90;
    public bool IsWarning => UsedPercent is >= 75 and < 90;
    public string Text => $"{SystemInfo.FormatKb(UsedKb)} used of {SystemInfo.FormatKb(TotalKb)} · {SystemInfo.FormatKb(FreeKb)} free";
    public string PercentText => $"{UsedPercent:0}%";
}

/// <summary>A snapshot of a remote machine, parsed from KEY=value lines printed by the probe scripts.</summary>
public sealed record SystemInfo
{
    public string OsFamily { get; init; } = "";
    public string Hostname { get; init; } = "";
    public string Os { get; init; } = "";
    public string Kernel { get; init; } = "";
    public string Architecture { get; init; } = "";
    public TimeSpan? Uptime { get; init; }
    public string IpAddresses { get; init; } = "";
    public string Cpu { get; init; } = "";
    public int? Cores { get; init; }
    public string LoadAverage { get; init; } = "";
    public double? CpuPercent { get; init; }
    public long? MemTotalKb { get; init; }
    public long? MemAvailableKb { get; init; }
    public long? SwapTotalKb { get; init; }
    public long? SwapFreeKb { get; init; }
    public IReadOnlyList<DiskUsage> Disks { get; init; } = [];
    public DateTime FetchedAt { get; init; } = DateTime.Now;

    public DeviceType DeviceType => OsFamily.Equals("Windows", StringComparison.OrdinalIgnoreCase) ? DeviceType.Windows
        : OsFamily.Equals("Linux", StringComparison.OrdinalIgnoreCase) ? DeviceType.Linux : DeviceType.Any;

    // ---- display helpers (bound directly by the UI) ----
    public string UptimeText => Uptime is not { } u ? "—"
        : u.TotalDays >= 1 ? $"{(int)u.TotalDays} d {u.Hours} h" : u.TotalHours >= 1 ? $"{u.Hours} h {u.Minutes} min" : $"{u.Minutes} min";
    public string CoresText => Cores is { } c ? $"{c} logical core{(c == 1 ? "" : "s")}" : "";
    public string LoadLabel => CpuPercent is not null ? "CPU usage" : "Load average (1, 5, 15 min)";
    public string LoadText => CpuPercent is { } p ? $"{p:0}%" : LoadAverage.Length > 0 ? LoadAverage : "—";

    public long MemUsedKb => MemTotalKb is { } t && MemAvailableKb is { } a ? Math.Max(0, t - a) : 0;
    public double MemUsedPercent => MemTotalKb is > 0 ? Math.Round(MemUsedKb * 100.0 / MemTotalKb.Value, 1) : 0;
    public bool HasMemory => MemTotalKb is > 0;
    public string MemHeadline => HasMemory ? $"{FormatKb(MemUsedKb)} / {FormatKb(MemTotalKb!.Value)}" : "—";
    public string MemText => HasMemory ? $"{MemUsedPercent:0}% used · {FormatKb(MemAvailableKb ?? 0)} available" : "";
    public bool MemIsCritical => MemUsedPercent >= 90;

    public bool HasSwap => SwapTotalKb is > 0;
    public long SwapUsedKb => SwapTotalKb is { } t && SwapFreeKb is { } f ? Math.Max(0, t - f) : 0;
    public double SwapUsedPercent => SwapTotalKb is > 0 ? Math.Round(SwapUsedKb * 100.0 / SwapTotalKb.Value, 1) : 0;
    public string SwapText => HasSwap ? $"Swap: {FormatKb(SwapUsedKb)} of {FormatKb(SwapTotalKb!.Value)} used" : "No swap";

    public long DiskTotalKb => Disks.Sum(d => d.TotalKb);
    public string DiskSummary => Disks.Count == 0 ? "No disks reported"
        : $"{Disks.Count} volume{(Disks.Count == 1 ? "" : "s")} · {FormatKb(Disks.Sum(d => d.FreeKb))} free of {FormatKb(DiskTotalKb)}";
    public string FetchedText => $"Updated {FetchedAt:t}";

    public static string FormatKb(long kb)
    {
        double value = kb;
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return value.ToString(Math.Round(value, 1) >= 100 || i == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[i];
    }

    /// <summary>Parses probe output. Unknown keys and noise (MOTD, banners) are ignored.</summary>
    public static SystemInfo? Parse(string output)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var disks = new List<DiskUsage>();
        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (key == "DISK")
            {
                var p = value.Split('|');
                if (p.Length >= 4 && long.TryParse(p[1], out var total) && long.TryParse(p[2], out var used) && long.TryParse(p[3], out var free)
                    && total > 0)
                {
                    var device = p.Length > 4 ? p[4].Trim() : "";
                    // Same device mounted twice (bind mounts) is listed once.
                    if (device.StartsWith('/') && !seenDevices.Add(device)) continue;
                    disks.Add(new DiskUsage(p[0].Trim(), total, used, free, device));
                }
                continue;
            }
            if (key.All(c => char.IsUpper(c) || c == '_')) values.TryAdd(key, value);
        }

        if (!values.ContainsKey("OS_FAMILY")) return null;

        string S(string k) => values.TryGetValue(k, out var v) ? v : "";
        long? L(string k) => long.TryParse(S(k), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
        double? D(string k) => double.TryParse(S(k), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

        return new SystemInfo
        {
            OsFamily = S("OS_FAMILY"),
            Hostname = S("HOSTNAME"),
            Os = S("OS"),
            Kernel = S("KERNEL"),
            Architecture = S("ARCH"),
            Uptime = L("UPTIME_S") is { } secs ? TimeSpan.FromSeconds(secs) : null,
            IpAddresses = S("IP"),
            Cpu = S("CPU"),
            Cores = L("CORES") is { } c ? (int)c : null,
            LoadAverage = S("LOADAVG"),
            CpuPercent = D("CPU_PCT"),
            MemTotalKb = L("MEM_TOTAL_KB"),
            MemAvailableKb = L("MEM_AVAIL_KB") ?? L("MEM_FREE_KB"),
            SwapTotalKb = L("SWAP_TOTAL_KB"),
            SwapFreeKb = L("SWAP_FREE_KB"),
            Disks = disks,
        };
    }
}

public sealed record ProbeResult(SystemInfo? Info, string? Error);

/// <summary>
/// Collects system details over a non-interactive ssh login (BatchMode, like Test connection).
/// The scripts only read: /proc, uname, df on Linux; CIM queries on Windows.
/// </summary>
public static class SystemProbe
{
    public const string LinuxScript = """
        echo "OS_FAMILY=$(uname -s)"
        echo "HOSTNAME=$(hostname 2>/dev/null || cat /etc/hostname 2>/dev/null)"
        if [ -r /etc/os-release ]; then (. /etc/os-release; echo "OS=${PRETTY_NAME:-$NAME}")
        elif [ -r /etc/redhat-release ]; then echo "OS=$(head -n1 /etc/redhat-release)"
        elif command -v lsb_release >/dev/null 2>&1; then echo "OS=$(lsb_release -ds | tr -d '"')"
        else echo "OS=$(uname -s) $(uname -r)"; fi
        echo "KERNEL=$(uname -r)"
        echo "ARCH=$(uname -m)"
        echo "UPTIME_S=$(cut -d. -f1 /proc/uptime 2>/dev/null)"
        echo "IP=$(hostname -I 2>/dev/null)"
        cpu=$(grep -m1 'model name' /proc/cpuinfo 2>/dev/null | cut -d: -f2- | sed 's/^ *//')
        [ -z "$cpu" ] && cpu=$(lscpu 2>/dev/null | sed -n 's/^Model name: *//p' | head -n1)
        echo "CPU=$cpu"
        echo "CORES=$(nproc 2>/dev/null || grep -c ^processor /proc/cpuinfo)"
        echo "LOADAVG=$(cut -d' ' -f1-3 /proc/loadavg 2>/dev/null)"
        awk '/^MemTotal:/{print "MEM_TOTAL_KB="$2} /^MemAvailable:/{print "MEM_AVAIL_KB="$2} /^MemFree:/{print "MEM_FREE_KB="$2} /^SwapTotal:/{print "SWAP_TOTAL_KB="$2} /^SwapFree:/{print "SWAP_FREE_KB="$2}' /proc/meminfo 2>/dev/null
        df -Pk 2>/dev/null | awk 'NR>1 && $1 ~ /^\/dev\// && $1 !~ /loop/ {print "DISK="$6"|"$2"|"$3"|"$4"|"$1}'
        """;

    public const string WindowsScript = """
        $ProgressPreference = 'SilentlyContinue'
        $o = Get-CimInstance Win32_OperatingSystem
        $cs = Get-CimInstance Win32_ComputerSystem
        $c = @(Get-CimInstance Win32_Processor)
        'OS_FAMILY=Windows'
        "HOSTNAME=$env:COMPUTERNAME"
        "OS=$($o.Caption)"
        "KERNEL=$($o.Version) (build $($o.BuildNumber))"
        "ARCH=$($o.OSArchitecture)"
        "UPTIME_S=$([int64]((Get-Date) - $o.LastBootUpTime).TotalSeconds)"
        "IP=$((@(Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=True') | ForEach-Object { $_.IPAddress } | Where-Object { $_ -match '^\d+\.' -and $_ -notlike '169.254.*' }) -join ' ')"
        "CPU=$($c[0].Name.Trim())"
        "CORES=$($cs.NumberOfLogicalProcessors)"
        "CPU_PCT=$([math]::Round(($c | Measure-Object LoadPercentage -Average).Average))"
        "MEM_TOTAL_KB=$($o.TotalVisibleMemorySize)"
        "MEM_AVAIL_KB=$($o.FreePhysicalMemory)"
        $pf = @(Get-CimInstance Win32_PageFileUsage)
        if ($pf.Count) {
          $size = ($pf | Measure-Object AllocatedBaseSize -Sum).Sum; $use = ($pf | Measure-Object CurrentUsage -Sum).Sum
          "SWAP_TOTAL_KB=$($size * 1024)"; "SWAP_FREE_KB=$(($size - $use) * 1024)"
        }
        Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object {
          "DISK=$($_.DeviceID)|$([int64]($_.Size / 1KB))|$([int64](($_.Size - $_.FreeSpace) / 1KB))|$([int64]($_.FreeSpace / 1KB))|$($_.VolumeName)"
        }
        """;

    /// <summary>Remote command for Windows: an encoded command avoids every quoting problem of cmd/PowerShell.</summary>
    public static IReadOnlyList<string> WindowsCommand()
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsScript));
        return ["powershell", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded];
    }

    public static async Task<ProbeResult> FetchAsync(OpenSshCli cli, string alias, string? configPath, DeviceType type, CancellationToken ct = default)
    {
        if (type != DeviceType.Windows)
        {
            var result = await Run(cli, alias, configPath, ["sh", "-s"], LinuxScript.Replace("\r\n", "\n") + "\n", ct);
            var info = SystemInfo.Parse(result.StdOut);
            bool unixLike = info is not null && !info.OsFamily.Contains("MINGW", StringComparison.OrdinalIgnoreCase)
                                             && !info.OsFamily.Contains("MSYS", StringComparison.OrdinalIgnoreCase)
                                             && !info.OsFamily.Contains("CYGWIN", StringComparison.OrdinalIgnoreCase);
            if (unixLike) return new ProbeResult(info, null);
            // 255 = ssh itself failed (auth, network): trying the Windows command won't help.
            if (type == DeviceType.Linux || result.ExitCode == 255 || result.TimedOut)
                return new ProbeResult(null, Explain(result, "Linux"));
        }

        var win = await Run(cli, alias, configPath, WindowsCommand(), null, ct);
        var winInfo = SystemInfo.Parse(win.StdOut);
        return winInfo is not null ? new ProbeResult(winInfo, null) : new ProbeResult(null, Explain(win, "Windows"));
    }

    private static Task<CliResult> Run(OpenSshCli cli, string alias, string? configPath, IEnumerable<string> command, string? input, CancellationToken ct)
    {
        var args = new List<string> { "-o", "BatchMode=yes", "-o", "ConnectTimeout=8", "-T" };
        if (configPath is not null) { args.Add("-F"); args.Add(configPath); }
        args.Add(alias);
        args.AddRange(command);
        return cli.RunAsync(cli.SshPath, args, TimeSpan.FromSeconds(40), ct, input);
    }

    private static string Explain(CliResult result, string tried)
    {
        if (result.TimedOut) return "Timed out waiting for the server.";
        var message = result.StdErr.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#<"))
                      ?? result.StdOut.Trim();
        if (message.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
            return "Login needs a password or passphrase. System details use key/agent login only (same as Test) — load the key into ssh-agent or set up a key.";
        return string.IsNullOrEmpty(message)
            ? $"The server didn't return system details using {tried} commands. Check the device type."
            : message;
    }
}
