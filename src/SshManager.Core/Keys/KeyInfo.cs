using System.Text.RegularExpressions;

namespace SshManager.Core.Keys;

public enum KeyFormat { OpenSsh, Pem, Putty }

public sealed record KeyInfo
{
    public required string PrivatePath { get; init; }
    public string Name => Path.GetFileName(PrivatePath);
    public string ConfigPath => "~/.ssh/" + Name;
    public string PublicPath => PrivatePath + ".pub";
    public bool HasPublic { get; init; }
    public KeyFormat Format { get; init; }
    public string? Type { get; init; }
    public int? Bits { get; init; }
    public string? Fingerprint { get; init; }
    public string? Comment { get; init; }

    /// <summary>null = could not tell (e.g. PuTTY keys).</summary>
    public bool? HasPassphrase { get; init; }

    /// <summary>Principals other than you/SYSTEM/Administrators that can read the key, if any.</summary>
    public IReadOnlyList<string> PermissionProblems { get; init; } = [];

    public string Summary
    {
        get
        {
            if (Format == KeyFormat.Putty) return "PuTTY key (.ppk) — convert to use with OpenSSH";
            var type = Type ?? "unknown type";
            return Bits is null ? type : $"{type} {Bits}";
        }
    }
}

public sealed partial record Fingerprint(int Bits, string Hash, string Comment, string Type)
{
    [GeneratedRegex(@"^(?<bits>\d+)\s+(?<hash>\S+)\s+(?<comment>.*?)\s*\((?<type>[^()]+)\)\s*$")]
    private static partial Regex LineRegex();

    /// <summary>Parses one line of <c>ssh-keygen -l</c>: "256 SHA256:abc user@pc (ED25519)".</summary>
    public static Fingerprint? Parse(string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (line is null) return null;
        var m = LineRegex().Match(line);
        if (!m.Success) return null;
        var comment = m.Groups["comment"].Value;
        return new Fingerprint(int.Parse(m.Groups["bits"].Value), m.Groups["hash"].Value,
            comment == "no comment" ? "" : comment, m.Groups["type"].Value);
    }
}
