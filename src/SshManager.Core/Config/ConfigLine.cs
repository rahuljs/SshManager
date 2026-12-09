namespace SshManager.Core.Config;

public enum LineKind { Blank, Comment, Directive }

/// <summary>
/// One physical line of an ssh_config file. The original text (<see cref="Raw"/>) and
/// line ending are kept verbatim so that untouched lines are written back byte-for-byte.
/// </summary>
public sealed class ConfigLine
{
    public string Raw { get; private set; }

    /// <summary>"\r\n", "\n" or "" (last line of a file without a trailing newline).</summary>
    public string LineEnding { get; internal set; }

    public LineKind Kind { get; private set; }
    public string Indent { get; private set; } = "";
    public string Keyword { get; private set; } = "";

    /// <summary>Text between keyword and value, e.g. " ", "\t" or " = ".</summary>
    public string Separator { get; private set; } = " ";
    public string Value { get; private set; } = "";

    private ConfigLine(string raw, string lineEnding)
    {
        Raw = raw;
        LineEnding = lineEnding;
        Reparse();
    }

    public static ConfigLine Parse(string raw, string lineEnding) => new(raw, lineEnding);

    public static ConfigLine CreateDirective(string indent, string keyword, string value, string lineEnding)
        => new($"{indent}{keyword} {value}", lineEnding);

    public static ConfigLine CreateRaw(string raw, string lineEnding) => new(raw, lineEnding);

    public bool IsKeyword(string keyword)
        => Kind == LineKind.Directive && Keyword.Equals(keyword, StringComparison.OrdinalIgnoreCase);

    /// <summary>Replaces the value, keeping the original indent, keyword casing and separator.</summary>
    public void SetValue(string value)
    {
        if (Kind != LineKind.Directive) throw new InvalidOperationException("Only directive lines have a value.");
        Raw = Indent + Keyword + Separator + value;
        Reparse();
    }

    public void SetRaw(string raw)
    {
        Raw = raw;
        Reparse();
    }

    public ConfigLine Clone() => new(Raw, LineEnding);

    public override string ToString() => Raw;

    private void Reparse()
    {
        Indent = "";
        Keyword = "";
        Separator = " ";
        Value = "";

        var s = Raw;
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        Indent = s[..i];

        if (i == s.Length) { Kind = LineKind.Blank; return; }
        if (s[i] == '#') { Kind = LineKind.Comment; return; }

        Kind = LineKind.Directive;
        int k = i;
        while (k < s.Length && !char.IsWhiteSpace(s[k]) && s[k] != '=') k++;
        Keyword = s[i..k];

        int v = k;
        while (v < s.Length && char.IsWhiteSpace(s[v])) v++;
        if (v < s.Length && s[v] == '=')
        {
            v++;
            while (v < s.Length && char.IsWhiteSpace(s[v])) v++;
        }

        var sep = s[k..v];
        Separator = sep.Length == 0 ? " " : sep;
        Value = s[v..].TrimEnd();
    }
}
