using System.Globalization;

namespace SshManager.Core.Remote;

public enum HealthLevel { Ok, Info, Warning, Critical }

public sealed record HealthIssue(HealthLevel Level, string Text);

/// <summary>Quick health snapshot for the all-hosts dashboard (one short read-only ssh call per host).</summary>
public sealed record HostHealth(
    TimeSpan? Uptime, double? Load1, int? Cpus, double? CpuPercent,
    long? MemTotalKb, long? MemAvailableKb,
    int? DiskMaxPercent, string? DiskMaxMount,
    int? FailedServices, IReadOnlyList<string> FailedNames,
    UpdatesReport? Updates)
{
    public double? MemUsedPercent => MemTotalKb is > 0 && MemAvailableKb is { } a ? 100.0 * (MemTotalKb.Value - a) / MemTotalKb.Value : null;
    public double? LoadPercent => CpuPercent ?? (Load1 is { } l && Cpus is > 0 ? 100.0 * l / Cpus.Value : null);

    public IReadOnlyList<HealthIssue> Issues
    {
        get
        {
            var list = new List<HealthIssue>();
            if (DiskMaxPercent is >= 95) list.Add(new(HealthLevel.Critical, $"Disk {DiskMaxMount} is {DiskMaxPercent}% full"));
            else if (DiskMaxPercent is >= 85) list.Add(new(HealthLevel.Warning, $"Disk {DiskMaxMount} is {DiskMaxPercent}% full"));
            if (MemUsedPercent is >= 95) list.Add(new(HealthLevel.Critical, $"Memory {MemUsedPercent:0}% used"));
            else if (MemUsedPercent is >= 90) list.Add(new(HealthLevel.Warning, $"Memory {MemUsedPercent:0}% used"));
            if (LoadPercent is >= 200) list.Add(new(HealthLevel.Critical, $"CPU overloaded ({LoadPercent:0}% of capacity)"));
            else if (LoadPercent is >= 100) list.Add(new(HealthLevel.Warning, $"CPU busy ({LoadPercent:0}% of capacity)"));
            if (FailedServices is > 0)
                list.Add(new(HealthLevel.Warning, $"{FailedServices} failed service{(FailedServices == 1 ? "" : "s")}" +
                    (FailedNames.Count > 0 ? ": " + string.Join(", ", FailedNames.Take(3)) : "")));
            if (Updates is { } u)
            {
                if (u.SecurityCount > 0) list.Add(new(HealthLevel.Warning, $"{u.SecurityCount} security update{(u.SecurityCount == 1 ? "" : "s")}"));
                else if (u.Updates.Count > 0) list.Add(new(HealthLevel.Info, $"{u.Updates.Count} update{(u.Updates.Count == 1 ? "" : "s")} available"));
                if (u.RebootRequired) list.Add(new(HealthLevel.Info, "Reboot required"));
            }
            return list.OrderByDescending(i => i.Level).ToList();
        }
    }

    public HealthLevel Level => Issues.Count == 0 ? HealthLevel.Ok : Issues.Max(i => i.Level);
}

public static class HealthProbe
{
    public const string LinuxHealth = """
        echo "UP=$(cut -d' ' -f1 /proc/uptime 2>/dev/null)"
        echo "LOAD=$(cut -d' ' -f1 /proc/loadavg 2>/dev/null)"
        echo "CPUS=$(nproc 2>/dev/null || grep -c ^processor /proc/cpuinfo)"
        awk '/^MemTotal:/{t=$2} /^MemAvailable:/{a=$2} END{print "MEM="t"|"a}' /proc/meminfo 2>/dev/null
        df -P -x tmpfs -x devtmpfs -x squashfs -x overlay -x iso9660 2>/dev/null | awk 'NR>1{p=$5; sub("%","",p); if (p+0>m) {m=p+0; d=$6}} END{if (d!="") print "DISK="m"|"d}'
        if command -v systemctl >/dev/null 2>&1; then
          f=$(systemctl list-units --type=service --state=failed --no-legend --no-pager --plain 2>/dev/null | awk '{print $1}')
          echo "FAILED=$(printf '%s' "$f" | grep -c .)"
          printf '%s\n' "$f" | head -n 5 | sed '/^$/d; s/^/FAILEDNAME=/'
        fi
        """;

    public const string WindowsHealth = """
        $os = Get-CimInstance Win32_OperatingSystem
        "UP=$([int]((Get-Date) - $os.LastBootUpTime).TotalSeconds)"
        "CPU=$([int](Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average)"
        "MEM=$($os.TotalVisibleMemorySize)|$($os.FreePhysicalMemory)"
        Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Where-Object Size -gt 0 |
          Sort-Object { ($_.Size - $_.FreeSpace) / $_.Size } -Descending | Select-Object -First 1 |
          ForEach-Object { "DISK=$([int](100 * ($_.Size - $_.FreeSpace) / $_.Size))|$($_.DeviceID)" }
        $failed = @(Get-CimInstance Win32_Service -Filter "StartMode='Auto' AND State='Stopped' AND ExitCode<>0")
        "FAILED=$($failed.Count)"
        $failed | Select-Object -First 5 | ForEach-Object { "FAILEDNAME=$($_.Name)" }
        if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') { 'REBOOT=1' }
        """;

    /// <summary>Linux includes the (cache-only) update check; Windows Update searches are too slow for a dashboard.</summary>
    public const string LinuxScript = LinuxHealth + "\n" + UpdatesProbe.LinuxScript;
    public const string WindowsScript = WindowsHealth;

    public static HostHealth Parse(string output)
    {
        TimeSpan? up = null; double? load = null, cpu = null; int? cpus = null, disk = null, failed = null;
        long? total = null, avail = null; string? mount = null;
        var failedNames = new List<string>();
        bool windows = false;
        var inv = CultureInfo.InvariantCulture;

        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq];
            var value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "UP" when double.TryParse(value, NumberStyles.Float, inv, out var s): up = TimeSpan.FromSeconds(s); break;
                case "LOAD" when double.TryParse(value, NumberStyles.Float, inv, out var l): load = l; break;
                case "CPUS" when int.TryParse(value, out var c): cpus = c; break;
                case "CPU" when double.TryParse(value, NumberStyles.Float, inv, out var p): cpu = p; windows = true; break;
                case "MEM":
                    var m = value.Split('|');
                    if (m.Length == 2 && long.TryParse(m[0], out var t) && long.TryParse(m[1], out var a)) { total = t; avail = a; }
                    break;
                case "DISK":
                    var d = value.Split('|', 2);
                    if (d.Length == 2 && int.TryParse(d[0], out var pct)) { disk = pct; mount = d[1]; }
                    break;
                case "FAILED" when int.TryParse(value, out var f): failed = f; break;
                case "FAILEDNAME" when value.Length > 0:
                    failedNames.Add(value.EndsWith(".service", StringComparison.Ordinal) ? value[..^8] : value);
                    break;
            }
        }

        UpdatesReport? updates = null;
        if (output.Contains("PM=", StringComparison.Ordinal)) updates = UpdatesProbe.Parse(output);
        else if (windows && output.Contains("REBOOT=1", StringComparison.Ordinal))
            updates = new UpdatesReport("windows", [], true, null, null, new Privilege(false, false, false));

        return new HostHealth(up, load, cpus, cpu, total, avail, disk, mount, failed, failedNames, updates);
    }
}
