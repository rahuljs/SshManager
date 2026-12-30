using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SshManager.Core.Config;
using SshManager.Core.State;

namespace SshManager.Core.Transfer;

/// <summary>The SSH Manager export file. Hosts travel as plain ssh config text, so nothing in them is lost.</summary>
public sealed class ExportFile
{
    public const string AppName = "SSH Manager";
    public const int CurrentFormat = 1;

    public string? App { get; set; }
    public int Format { get; set; }
    public DateTime Exported { get; set; }
    public string? Config { get; set; }
    /// <summary>alias → what SSH Manager remembers about that host.</summary>
    public Dictionary<string, HostExtras?>? Extras { get; set; }
}

/// <param name="Basics">Favourites, device types, start folders and sites.</param>
public sealed record ExportOptions(bool Basics = true, bool Commands = true, bool Tunnels = true);

/// <summary>Writes hosts to a file: SSH Manager's own format, or a plain ssh config. Never passwords or key contents.</summary>
public static class HostExporter
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyProperties = true,
    };

    public static string ToConfig(IEnumerable<ConfigBlock> blocks, string sshDirectory)
        => "# Exported from SSH Manager\n\n" + Text(blocks, sshDirectory);

    public static string ToJson(IEnumerable<ConfigBlock> blocks, AppState state, string sshDirectory, ExportOptions options, DateTime now)
    {
        var list = blocks.ToList();
        var extras = new Dictionary<string, HostExtras?>(StringComparer.OrdinalIgnoreCase);
        foreach (var alias in list.Where(b => !b.IsWildcard).Select(b => b.Alias).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var e = HostExtras.Of(state, alias);
            if (!options.Basics) { e.Favorite = false; e.DeviceType = null; e.StartFolder = null; e.Sites.Clear(); }
            if (!options.Commands) e.Commands.Clear();
            if (!options.Tunnels) e.Tunnels.Clear();
            if (!e.IsEmpty) extras[alias] = e;
        }
        return JsonSerializer.Serialize(new ExportFile
        {
            App = ExportFile.AppName,
            Format = ExportFile.CurrentFormat,
            Exported = now,
            Config = Text(list, sshDirectory),
            Extras = extras,
        }, Json);
    }

    /// <summary>Key files the hosts point to: the other PC needs them, and they are never in the export.</summary>
    public static IReadOnlyList<string> KeyFiles(IEnumerable<ConfigBlock> blocks, string sshDirectory)
        => blocks.SelectMany(b => b.GetAll("IdentityFile")).Select(v => PortablePath(v, sshDirectory).Trim('"'))
            .Where(v => !v.Equals("none", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string Text(IEnumerable<ConfigBlock> blocks, string sshDirectory)
    {
        var sb = new StringBuilder();
        foreach (var block in blocks)
        {
            var lines = block.Clone().AllLines.ToList();
            while (lines[^1].Kind == LineKind.Blank) lines.RemoveAt(lines.Count - 1);
            foreach (var line in lines)
            {
                if (line.IsKeyword("IdentityFile") || line.IsKeyword("CertificateFile"))
                {
                    var portable = PortablePath(line.Value, sshDirectory);
                    if (portable != line.Value) line.SetValue(portable);
                }
                sb.Append(line.Raw).Append('\n');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>C:\Users\me\.ssh\key → ~/.ssh/key, which also works on another PC (and hides the Windows user name).</summary>
    private static string PortablePath(string value, string sshDirectory)
    {
        var path = value.Trim().Trim('"');
        if (!Path.IsPathRooted(path) || path.Contains('%')) return value;
        try
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(sshDirectory), Path.GetFullPath(path));
            if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal)) return value;
            var portable = "~/.ssh/" + relative.Replace('\\', '/');
            return portable.Contains(' ') ? $"\"{portable}\"" : portable;
        }
        catch (ArgumentException) { return value; }
    }
}
