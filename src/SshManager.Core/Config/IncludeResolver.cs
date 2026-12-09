namespace SshManager.Core.Config;

/// <summary>
/// Finds the files pulled in by <c>Include</c> lines. Relative paths are relative to the
/// ssh directory (as ssh does for user configs); wildcards in the file name are expanded
/// and sorted, like ssh's glob.
/// </summary>
public static class IncludeResolver
{
    public static IReadOnlyList<string> Resolve(SshConfigDocument doc, string sshDirectory, string mainPath, int maxDepth = 5)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(mainPath) };
        Walk(doc, sshDirectory, result, seen, maxDepth);
        return result;
    }

    private static void Walk(SshConfigDocument doc, string sshDirectory, List<string> result, HashSet<string> seen, int depth)
    {
        if (depth <= 0) return;
        foreach (var value in doc.Includes)
        {
            foreach (var token in Tokens(value))
            {
                foreach (var file in Expand(token, sshDirectory))
                {
                    if (!seen.Add(file)) continue;
                    result.Add(file);
                    try
                    {
                        var child = SshConfigDocument.Parse(File.ReadAllText(file));
                        Walk(child, sshDirectory, result, seen, depth - 1);
                    }
                    catch (IOException) { /* unreadable include: listed, not followed */ }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }

    public static IEnumerable<string> Expand(string token, string sshDirectory)
    {
        if (token.Contains('%') || token.Contains('$')) yield break; // runtime tokens: cannot resolve
        var path = HostValidator.ExpandPath(token, sshDirectory);
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        if (dir is null || !Directory.Exists(dir) || dir.IndexOfAny(['*', '?']) >= 0) yield break;

        if (name.IndexOfAny(['*', '?']) >= 0)
        {
            foreach (var f in Directory.GetFiles(dir, name).OrderBy(f => f, StringComparer.Ordinal))
                yield return Path.GetFullPath(f);
        }
        else if (File.Exists(path))
        {
            yield return path;
        }
    }

    private static IEnumerable<string> Tokens(string value)
    {
        // Include accepts several space-separated paths, optionally quoted.
        int i = 0;
        while (i < value.Length)
        {
            while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
            if (i >= value.Length) yield break;
            if (value[i] == '"')
            {
                int end = value.IndexOf('"', i + 1);
                if (end < 0) end = value.Length;
                yield return value[(i + 1)..end];
                i = end + 1;
            }
            else
            {
                int end = i;
                while (end < value.Length && !char.IsWhiteSpace(value[end])) end++;
                yield return value[i..end];
                i = end;
            }
        }
    }
}
