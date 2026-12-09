namespace SshManager.Core.Diff;

public enum DiffKind { Same, Added, Removed, Gap }

public sealed record DiffLine(DiffKind Kind, string Text, int? OldNumber, int? NewNumber)
{
    public string Prefix => Kind switch { DiffKind.Added => "+", DiffKind.Removed => "-", DiffKind.Gap => "…", _ => " " };
}

/// <summary>Line diff (LCS) with unchanged runs collapsed to a few lines of context.</summary>
public static class TextDiff
{
    public static IReadOnlyList<DiffLine> Compute(string oldText, string newText, int context = 3)
    {
        var a = SplitLines(oldText);
        var b = SplitLines(newText);

        // Trim common prefix/suffix so the LCS table stays small for typical edits.
        int prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
        int suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;

        var full = new List<DiffLine>();
        for (int i = 0; i < prefix; i++) full.Add(new(DiffKind.Same, a[i], i + 1, i + 1));
        full.AddRange(Middle(a, b, prefix, a.Length - suffix, b.Length - suffix));
        for (int i = 0; i < suffix; i++)
        {
            int ai = a.Length - suffix + i, bi = b.Length - suffix + i;
            full.Add(new(DiffKind.Same, a[ai], ai + 1, bi + 1));
        }

        return Collapse(full, context);
    }

    public static bool HasChanges(IReadOnlyList<DiffLine> diff) => diff.Any(d => d.Kind is DiffKind.Added or DiffKind.Removed);

    private static IEnumerable<DiffLine> Middle(string[] a, string[] b, int start, int aEnd, int bEnd)
    {
        int n = aEnd - start, m = bEnd - start;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        int x = 0, y = 0;
        while (x < n || y < m)
        {
            if (x < n && y < m && a[start + x] == b[start + y])
            {
                yield return new(DiffKind.Same, a[start + x], start + x + 1, start + y + 1);
                x++; y++;
            }
            else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y]))
            {
                yield return new(DiffKind.Added, b[start + y], null, start + y + 1);
                y++;
            }
            else
            {
                yield return new(DiffKind.Removed, a[start + x], start + x + 1, null);
                x++;
            }
        }
    }

    private static IReadOnlyList<DiffLine> Collapse(List<DiffLine> lines, int context)
    {
        var keep = new bool[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == DiffKind.Same) continue;
            for (int k = Math.Max(0, i - context); k <= Math.Min(lines.Count - 1, i + context); k++) keep[k] = true;
        }

        var result = new List<DiffLine>();
        bool inGap = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (keep[i]) { result.Add(lines[i]); inGap = false; }
            else if (!inGap) { result.Add(new(DiffKind.Gap, "", null, null)); inGap = true; }
        }
        return result;
    }

    private static string[] SplitLines(string text)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }
}
