using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using SshManager.Core.Tools;

namespace SshManager.Core.Remote;

public enum Exposure { LocalOnly, SpecificAddress, AllInterfaces }

/// <summary>One listening port (IPv4 and IPv6 sockets of the same port merged).</summary>
public sealed record ListeningPort(string Protocol, int Port, IReadOnlyList<string> Addresses, string Process)
{
    public Exposure Exposure => Addresses.Select(PortsProbe.ExposureOf).DefaultIfEmpty(Exposure.LocalOnly).Max();
    public string Service => KnownPorts.Name(Port, Protocol);
    public string? Risk => Exposure == Exposure.LocalOnly ? null : KnownPorts.Risk(Port, Protocol);
}

public static class KnownPorts
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [20] = "FTP data", [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "SMTP", [53] = "DNS", [80] = "HTTP",
        [110] = "POP3", [111] = "rpcbind", [123] = "NTP", [135] = "Windows RPC", [139] = "NetBIOS", [143] = "IMAP",
        [443] = "HTTPS", [445] = "SMB", [465] = "SMTPS", [587] = "Mail submission", [993] = "IMAPS", [995] = "POP3S",
        [1433] = "SQL Server", [2049] = "NFS", [2082] = "cPanel", [2083] = "cPanel (SSL)", [2086] = "WHM", [2087] = "WHM (SSL)",
        [2095] = "Webmail", [2096] = "Webmail (SSL)", [2375] = "Docker API", [2376] = "Docker API (TLS)", [3000] = "Node / dev server",
        [3306] = "MySQL / MariaDB", [3389] = "Remote Desktop", [4190] = "ManageSieve", [5000] = "Dev server", [5432] = "PostgreSQL",
        [5900] = "VNC", [5985] = "WinRM", [5986] = "WinRM (SSL)", [6379] = "Redis", [7080] = "LiteSpeed admin", [8000] = "HTTP (dev)",
        [8080] = "HTTP (alt)", [8443] = "HTTPS (alt)", [8888] = "HTTP (alt)", [9000] = "PHP-FPM", [9090] = "Prometheus / Cockpit",
        [9200] = "Elasticsearch", [11211] = "Memcached", [27017] = "MongoDB",
    };

    private static readonly Dictionary<int, string> Risks = new()
    {
        [21] = "FTP sends passwords unencrypted — prefer SFTP.",
        [23] = "Telnet is unencrypted — disable it.",
        [111] = "rpcbind open to the network is a common attack target.",
        [135] = "Windows RPC should not be reachable from the internet.",
        [139] = "NetBIOS/SMB should not be reachable from the internet.",
        [445] = "SMB should not be reachable from the internet.",
        [2375] = "Unencrypted Docker API = root access for anyone who can reach it.",
        [3306] = "Database listens on all interfaces — usually it should be localhost only.",
        [3389] = "Remote Desktop open to the internet is heavily attacked — keep it behind a VPN.",
        [5432] = "Database listens on all interfaces — usually it should be localhost only.",
        [5900] = "VNC is often weakly protected — keep it behind a VPN or SSH tunnel.",
        [6379] = "Redis has no password by default — it should be localhost only.",
        [9000] = "PHP-FPM must never be reachable from outside.",
        [9200] = "Elasticsearch has no auth by default — keep it private.",
        [11211] = "Memcached open to the network can be abused — localhost only.",
        [27017] = "Database listens on all interfaces — usually it should be localhost only.",
        [1433] = "Database listens on all interfaces — usually it should be localhost only.",
    };

    /// <summary>Ports tested from this PC even if the server doesn't list them (e.g. shared hosting hides other users' sockets).</summary>
    public static readonly int[] CommonTcp =
        [21, 22, 25, 53, 80, 110, 143, 443, 465, 587, 993, 995, 2082, 2083, 2086, 2087, 2095, 2096, 3306, 3389, 5432, 6379, 8080, 8443, 27017];

    public static string Name(int port, string protocol = "tcp") => Names.TryGetValue(port, out var n) ? n : "";
    public static string? Risk(int port, string protocol = "tcp") => protocol == "tcp" && Risks.TryGetValue(port, out var r) ? r : null;
}

/// <summary>Lists listening sockets on the server (ss / netstat / /proc/net, or Get-NetTCPConnection).</summary>
public static partial class PortsProbe
{
    public const string LinuxScript = """
        if command -v ss >/dev/null 2>&1; then
          ss -tulnp 2>/dev/null | awk 'NR>1 {print "PORT="$1"|"$5"|"$7}'
        elif command -v netstat >/dev/null 2>&1; then
          netstat -tulnp 2>/dev/null | awk '$1 ~ /^(tcp|udp)/ { p = ($1 ~ /^udp/) ? $6 : $7; print "PORT="$1"|"$4"|"p }'
        else
          for f in tcp tcp6; do [ -r /proc/net/$f ] && awk -v p=$f 'NR>1 && $4=="0A" {print "PROCNET="p"|"$2}' /proc/net/$f; done
          for f in udp udp6; do [ -r /proc/net/$f ] && awk -v p=$f 'NR>1 && $4=="07" {print "PROCNET="p"|"$2}' /proc/net/$f; done
        fi
        """;

    public const string WindowsScript = """
        Get-NetTCPConnection -State Listen | ForEach-Object { "PORT=tcp|$($_.LocalAddress):$($_.LocalPort)|$((Get-Process -Id $_.OwningProcess).ProcessName)" }
        Get-NetUDPEndpoint | ForEach-Object { "PORT=udp|$($_.LocalAddress):$($_.LocalPort)|$((Get-Process -Id $_.OwningProcess).ProcessName)" }
        """;

    [GeneratedRegex(@"\(\(""([^""]+)""")]
    private static partial Regex SsProcess();

    public static async Task<(IReadOnlyList<ListeningPort> Ports, string? Error)> FetchAsync(
        OpenSshCli cli, string alias, string? configPath, DeviceType type, CancellationToken ct = default)
    {
        var run = await RemoteShell.RunAsync(cli, alias, configPath, type, LinuxScript, WindowsScript, TimeSpan.FromSeconds(40), ct);
        return run.Ok ? (Parse(run.Output), null) : ([], run.Error);
    }

    public static IReadOnlyList<ListeningPort> Parse(string output)
    {
        var raw = new List<(string Proto, string Address, int Port, string Process)>();
        foreach (var line0 in output.Split('\n'))
        {
            var line = line0.TrimEnd('\r');
            if (line.StartsWith("PORT="))
            {
                var p = line[5..].Split('|');
                if (p.Length < 2 || !TrySplitEndpoint(p[1], out var addr, out var port)) continue;
                raw.Add((Proto(p[0]), addr, port, ProcessName(p.Length > 2 ? p[2] : "")));
            }
            else if (line.StartsWith("PROCNET="))
            {
                var p = line[8..].Split('|');
                if (p.Length == 2 && TryDecodeProcNet(p[1], out var addr, out var port)) raw.Add((Proto(p[0]), addr, port, ""));
            }
        }

        return raw
            .Where(r => !(r.Proto == "udp" && r.Port >= 49152)) // ephemeral client sockets, not services
            .GroupBy(r => (r.Proto, r.Port))
            .Select(g => new ListeningPort(g.Key.Proto, g.Key.Port,
                g.Select(r => r.Address).Distinct().ToList(),
                string.Join(", ", g.Select(r => r.Process).Where(s => s.Length > 0).Distinct())))
            .OrderBy(p => p.Protocol).ThenBy(p => p.Port)
            .ToList();
    }

    private static string Proto(string s) => s.StartsWith("udp", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp";

    private static string ProcessName(string s)
    {
        s = s.Trim();
        if (s is "" or "-") return "";
        var m = SsProcess().Match(s);
        if (m.Success) return m.Groups[1].Value;
        int slash = s.IndexOf('/');                // netstat: 1234/nginx: master
        if (slash >= 0) s = s[(slash + 1)..];
        int colon = s.IndexOf(':');
        return (colon >= 0 ? s[..colon] : s).Trim();
    }

    /// <summary>"0.0.0.0:22", "[::]:443", "*:80", "127.0.0.53%lo:53", ":::22" → address + port.</summary>
    public static bool TrySplitEndpoint(string endpoint, out string address, out int port)
    {
        address = "";
        port = 0;
        int i = endpoint.LastIndexOf(':');
        if (i < 0 || !int.TryParse(endpoint[(i + 1)..], out port)) return false;
        address = endpoint[..i].Trim('[', ']');
        int pct = address.IndexOf('%');
        if (pct >= 0) address = address[..pct];
        return true;
    }

    /// <summary>/proc/net/tcp local_address "0100007F:0016" (little-endian words) → 127.0.0.1, 22.</summary>
    public static bool TryDecodeProcNet(string hex, out string address, out int port)
    {
        address = "";
        port = 0;
        var parts = hex.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.HexNumber, null, out port)) return false;
        var h = parts[0];
        if (h.Length is not (8 or 32)) return false;
        var bytes = new byte[h.Length / 2];
        for (int word = 0; word < h.Length / 8; word++)
            for (int b = 0; b < 4; b++)
                bytes[word * 4 + b] = Convert.ToByte(h.Substring(word * 8 + (3 - b) * 2, 2), 16);
        address = new IPAddress(bytes).ToString();
        return true;
    }

    public static Exposure ExposureOf(string address) => address switch
    {
        "" or "*" or "0.0.0.0" or "::" => Exposure.AllInterfaces,
        _ when address.StartsWith("127.") || address == "::1" || address.StartsWith("::ffff:127.")
               || address.Equals("localhost", StringComparison.OrdinalIgnoreCase) => Exposure.LocalOnly,
        _ => Exposure.SpecificAddress,
    };

    /// <summary>TCP connect test from this PC: true = open, false = closed or filtered by a firewall.</summary>
    public static async Task<IReadOnlyDictionary<int, bool>> ReachableFromHereAsync(string host, IEnumerable<int> ports,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(2.5);
        IPAddress[] addresses;
        try { addresses = await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException) { throw new InvalidOperationException($"Could not resolve {host}."); }
        var target = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.First();

        using var gate = new SemaphoreSlim(16);
        var tasks = ports.Distinct().Select(async port =>
        {
            await gate.WaitAsync(ct);
            try
            {
                using var client = new TcpClient(target.AddressFamily);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(limit);
                try
                {
                    await client.ConnectAsync(target, port, cts.Token);
                    return (port, true);
                }
                catch (Exception e) when (e is SocketException or OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested();
                    return (port, false);
                }
            }
            finally { gate.Release(); }
        });
        return (await Task.WhenAll(tasks)).ToDictionary(t => t.port, t => t.Item2);
    }
}
