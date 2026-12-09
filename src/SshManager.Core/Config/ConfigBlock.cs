using System.Text.RegularExpressions;

namespace SshManager.Core.Config;

/// <summary>
/// A <c>Host</c> or <c>Match</c> section: the column-0 comments directly above it,
/// the header line, and every line up to the next section.
/// </summary>
public sealed partial class ConfigBlock
{
    private const string DefaultIndent = "    ";

    [GeneratedRegex(@"^\s*#\s*group\s*:\s*(?<g>.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex GroupRegex();

    public ConfigBlock(ConfigLine header)
    {
        if (!(header.IsKeyword("Host") || header.IsKeyword("Match")))
            throw new ArgumentException("Header must be a Host or Match line.", nameof(header));
        Header = header;
    }

    public List<ConfigLine> LeadingComments { get; } = new();
    public ConfigLine Header { get; }
    public List<ConfigLine> Body { get; } = new();

    public bool IsMatch => Header.IsKeyword("Match");
    public string Patterns => Header.Value;

    /// <summary>First pattern of the Host line, used as the alias for connecting.</summary>
    public string Alias => Patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    public bool IsWildcard => IsMatch || Patterns.IndexOfAny(['*', '?', '!']) >= 0;

    public IEnumerable<ConfigLine> AllLines => LeadingComments.Append(Header).Concat(Body);

    public IEnumerable<ConfigLine> Directives => Body.Where(l => l.Kind == LineKind.Directive);

    public string? Get(string keyword) => Body.FirstOrDefault(l => l.IsKeyword(keyword))?.Value;

    public IReadOnlyList<string> GetAll(string keyword)
        => Body.Where(l => l.IsKeyword(keyword)).Select(l => l.Value).ToList();

    /// <summary>
    /// Sets the first occurrence of <paramref name="keyword"/> (other occurrences are kept).
    /// A null or blank value removes every occurrence. A new directive is inserted after the
    /// block's last directive, using the block's existing indentation.
    /// </summary>
    public void Set(string keyword, string? value, string newLine)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Remove(keyword);
            return;
        }

        value = value.Trim();
        var existing = Body.FirstOrDefault(l => l.IsKeyword(keyword));
        if (existing is not null)
        {
            if (existing.Value != value) existing.SetValue(value);
            return;
        }

        var line = ConfigLine.CreateDirective(BodyIndent, keyword, value, newLine);
        int insertAt = InsertIndex;
        // The line before the insert point may be the last line of a file without a newline.
        if (insertAt > 0 && Body[insertAt - 1].LineEnding.Length == 0) Body[insertAt - 1].LineEnding = newLine;
        else if (insertAt == 0 && Header.LineEnding.Length == 0) Header.LineEnding = newLine;
        Body.Insert(insertAt, line);
    }

    public void Remove(string keyword) => Body.RemoveAll(l => l.IsKeyword(keyword));

    public void SetPatterns(string patterns)
    {
        if (string.IsNullOrWhiteSpace(patterns)) throw new ArgumentException("Host patterns cannot be empty.");
        Header.SetValue(patterns.Trim());
    }

    /// <summary>Group from a <c># group: Name</c> comment directly above the Host line.</summary>
    public string? Group
    {
        get
        {
            foreach (var line in LeadingComments)
            {
                var m = GroupRegex().Match(line.Raw);
                if (m.Success) return m.Groups["g"].Value;
            }
            return null;
        }
    }

    public void SetGroup(string? group, string newLine)
    {
        var existing = LeadingComments.FirstOrDefault(l => GroupRegex().IsMatch(l.Raw));
        if (string.IsNullOrWhiteSpace(group))
        {
            if (existing is not null) LeadingComments.Remove(existing);
            return;
        }

        var raw = "# group: " + group.Trim();
        if (existing is not null) existing.SetRaw(raw);
        else LeadingComments.Insert(0, ConfigLine.CreateRaw(raw, newLine));
    }

    private string BodyIndent => Directives.FirstOrDefault()?.Indent is { Length: > 0 } indent ? indent : DefaultIndent;

    private int InsertIndex
    {
        get
        {
            int last = Body.FindLastIndex(l => l.Kind == LineKind.Directive);
            return last + 1;
        }
    }

    public ConfigBlock Clone()
    {
        var copy = new ConfigBlock(Header.Clone());
        copy.LeadingComments.AddRange(LeadingComments.Select(l => l.Clone()));
        copy.Body.AddRange(Body.Select(l => l.Clone()));
        return copy;
    }
}
