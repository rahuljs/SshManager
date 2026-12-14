namespace SshManager.Core.Tunnels;

/// <summary>
/// A tunnel to start with <c>ssh -N</c>. Forwards already written in the host's config
/// (LocalForward etc.) always apply; <see cref="LocalForwards"/> and friends add extra ones.
/// </summary>
public sealed class TunnelSpec
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Alias { get; set; } = "";
    public List<string> LocalForwards { get; set; } = new();
    public List<string> RemoteForwards { get; set; } = new();
    public List<string> DynamicForwards { get; set; } = new();

    /// <summary>Arguments for ssh.exe. BatchMode makes a tunnel fail fast instead of waiting for a password.</summary>
    public IReadOnlyList<string> BuildArgs(string? configPath)
    {
        var args = new List<string>
        {
            "-N",
            "-o", "ExitOnForwardFailure=yes",
            "-o", "RemoteCommand=none", // a host's RemoteCommand would otherwise run (or conflict) in the tunnel
            "-o", "RequestTTY=no",
            "-o", "BatchMode=yes",
            "-o", "ServerAliveInterval=30",
            "-o", "ServerAliveCountMax=3",
        };
        if (configPath is not null) { args.Add("-F"); args.Add(configPath); }
        foreach (var f in LocalForwards.Where(NotBlank)) { args.Add("-L"); args.Add(Normalize(f)); }
        foreach (var f in RemoteForwards.Where(NotBlank)) { args.Add("-R"); args.Add(Normalize(f)); }
        foreach (var f in DynamicForwards.Where(NotBlank)) { args.Add("-D"); args.Add(f.Trim()); }
        args.Add(Alias);
        return args;
    }

    public string Summary
    {
        get
        {
            var parts = LocalForwards.Where(NotBlank).Select(f => "L " + f.Trim())
                .Concat(RemoteForwards.Where(NotBlank).Select(f => "R " + f.Trim()))
                .Concat(DynamicForwards.Where(NotBlank).Select(f => "D " + f.Trim()));
            var text = string.Join(", ", parts);
            return text.Length == 0 ? "forwards from host config" : text;
        }
    }

    /// <summary>Config syntax is "8080 localhost:80"; the -L flag wants "8080:localhost:80".</summary>
    public static string Normalize(string forward)
    {
        var parts = forward.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 ? parts[0] + ":" + parts[1] : forward.Trim();
    }

    private static bool NotBlank(string s) => !string.IsNullOrWhiteSpace(s);
}
