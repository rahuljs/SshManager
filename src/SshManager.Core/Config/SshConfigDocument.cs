using System.Text;

namespace SshManager.Core.Config;

/// <summary>
/// Lossless model of an ssh_config file. <c>Parse(text).ToText() == text</c> for any input:
/// comments, ordering, indentation, separators, line endings and BOM are all preserved.
/// Edits touch only the lines they change.
/// </summary>
public sealed class SshConfigDocument
{
    /// <summary>Lines before the first Host/Match section (global options, Include, comments).</summary>
    public List<ConfigLine> Preamble { get; } = new();
    public List<ConfigBlock> Blocks { get; } = new();

    /// <summary>Line ending used for new lines: the file's own style, or CRLF for a new file.</summary>
    public string NewLine { get; private set; } = Tools.Platform.NewLine;
    public bool HasBom { get; private set; }

    public IEnumerable<ConfigLine> AllLines => Preamble.Concat(Blocks.SelectMany(b => b.AllLines));

    public IEnumerable<string> Includes
        => AllLines.Where(l => l.IsKeyword("Include")).Select(l => l.Value);

    public static SshConfigDocument Parse(string text)
    {
        var doc = new SshConfigDocument();
        if (text.Length > 0 && text[0] == '﻿')
        {
            doc.HasBom = true;
            text = text[1..];
        }

        if (text.Contains("\r\n")) doc.NewLine = "\r\n";
        else if (text.Contains('\n')) doc.NewLine = "\n";

        List<ConfigLine> current = doc.Preamble;
        foreach (var line in SplitLines(text))
        {
            if (line.IsKeyword("Host") || line.IsKeyword("Match"))
            {
                var block = new ConfigBlock(line);

                // Column-0 comments directly above the header belong to this block.
                int start = current.Count;
                while (start > 0 && current[start - 1].Kind == LineKind.Comment && current[start - 1].Indent.Length == 0)
                    start--;
                block.LeadingComments.AddRange(current.Skip(start));
                current.RemoveRange(start, current.Count - start);

                doc.Blocks.Add(block);
                current = block.Body;
            }
            else
            {
                current.Add(line);
            }
        }

        return doc;
    }

    public string ToText()
    {
        var lines = AllLines.ToList();
        var sb = new StringBuilder();
        if (HasBom) sb.Append('﻿');
        for (int i = 0; i < lines.Count; i++)
        {
            sb.Append(lines[i].Raw);
            var ending = lines[i].LineEnding;
            if (ending.Length == 0 && i < lines.Count - 1) ending = NewLine;
            sb.Append(ending);
        }
        return sb.ToString();
    }

    public ConfigBlock? FindHost(string alias)
        => Blocks.FirstOrDefault(b => !b.IsMatch &&
            b.Patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                      .Contains(alias, StringComparer.OrdinalIgnoreCase));

    /// <summary>Appends a new <c>Host</c> section at the end of the file.</summary>
    public ConfigBlock AddHost(string alias, string? group = null)
    {
        if (string.IsNullOrWhiteSpace(alias)) throw new ArgumentException("Alias cannot be empty.", nameof(alias));

        EnsureSeparatedFromPrevious(LastContainer);
        var block = new ConfigBlock(ConfigLine.CreateDirective("", "Host", alias.Trim(), NewLine));
        block.SetGroup(group, NewLine);
        Blocks.Add(block);
        return block;
    }

    /// <summary>Appends a section from another file, using this file's line endings.</summary>
    public ConfigBlock AddBlock(ConfigBlock source)
    {
        EnsureSeparatedFromPrevious(LastContainer);
        var copy = source.Clone();
        foreach (var line in copy.AllLines) line.LineEnding = NewLine;
        Blocks.Add(copy);
        return copy;
    }

    /// <summary>Inserts a copy of <paramref name="source"/> right after it, renamed to <paramref name="newAlias"/>.</summary>
    public ConfigBlock Duplicate(ConfigBlock source, string newAlias)
    {
        int index = IndexOf(source);
        EnsureSeparatedFromPrevious(source.Body);

        var copy = source.Clone();
        copy.SetPatterns(newAlias);
        // Keep only the group tag; descriptive comments describe the original host.
        var group = copy.Group;
        copy.LeadingComments.Clear();
        copy.SetGroup(group, NewLine);
        foreach (var line in copy.AllLines.Where(l => l.LineEnding.Length == 0)) line.LineEnding = NewLine;

        Blocks.Insert(index + 1, copy);
        return copy;
    }

    public void Remove(ConfigBlock block)
    {
        int index = IndexOf(block);
        Blocks.RemoveAt(index);
    }

    /// <summary>Text of one block as shown in the raw editor (every line followed by a newline).</summary>
    public string BlockToText(ConfigBlock block, string? newLine = null)
    {
        var nl = newLine ?? NewLine;
        var sb = new StringBuilder();
        foreach (var line in block.AllLines) sb.Append(line.Raw).Append(nl);
        return sb.ToString();
    }

    /// <summary>
    /// Replaces a block with hand-edited text. The text must contain exactly one Host/Match
    /// section, optionally preceded by comments.
    /// </summary>
    public ConfigBlock ReplaceBlock(ConfigBlock block, string text)
    {
        int index = IndexOf(block);
        var parsed = Parse(text);

        if (parsed.Blocks.Count != 1)
            throw new FormatException($"Expected exactly one Host or Match section, found {parsed.Blocks.Count}.");
        if (parsed.Preamble.Any(l => l.Kind == LineKind.Directive))
            throw new FormatException("Options must come after the Host line.");

        var replacement = parsed.Blocks[0];
        replacement.LeadingComments.InsertRange(0, parsed.Preamble);
        foreach (var line in replacement.AllLines) line.LineEnding = NewLine;

        // Keep the original ending of the file's last line if this was the last block.
        if (index == Blocks.Count - 1 && block.AllLines.Last().LineEnding.Length == 0)
            replacement.AllLines.Last().LineEnding = "";

        Blocks[index] = replacement;
        return replacement;
    }

    private int IndexOf(ConfigBlock block)
    {
        int index = Blocks.IndexOf(block);
        if (index < 0) throw new ArgumentException("Block is not part of this document.", nameof(block));
        return index;
    }

    private List<ConfigLine> LastContainer => Blocks.Count > 0 ? Blocks[^1].Body : Preamble;

    /// <summary>Makes sure <paramref name="lines"/> ends with a newline and one blank line.</summary>
    private void EnsureSeparatedFromPrevious(List<ConfigLine> lines)
    {
        var last = lines.Count > 0
            ? lines[^1]
            : ReferenceEquals(lines, Preamble) ? null : Blocks.First(b => ReferenceEquals(b.Body, lines)).Header;
        if (last is null) return;

        if (last.LineEnding.Length == 0) last.LineEnding = NewLine;
        if (last.Kind != LineKind.Blank) lines.Add(ConfigLine.CreateRaw("", NewLine));
    }

    private static IEnumerable<ConfigLine> SplitLines(string text)
    {
        int start = 0;
        while (start < text.Length)
        {
            int nl = text.IndexOf('\n', start);
            if (nl < 0)
            {
                yield return ConfigLine.Parse(text[start..], "");
                yield break;
            }

            bool crlf = nl > start && text[nl - 1] == '\r';
            var raw = text[start..(crlf ? nl - 1 : nl)];
            yield return ConfigLine.Parse(raw, crlf ? "\r\n" : "\n");
            start = nl + 1;
        }
    }
}
