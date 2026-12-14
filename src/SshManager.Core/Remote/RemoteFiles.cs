using System.Globalization;
using System.Text;

namespace SshManager.Core.Remote;

/// <summary>One entry in a remote folder listing.</summary>
public sealed record RemoteFileEntry(string Name, bool IsFolder, bool IsLink, long Size, string Modified, string Owner)
{
    public string SizeText => IsFolder ? "" : RemoteFiles.FormatSize(Size);
    public string Kind => IsFolder ? (IsLink ? "folder link" : "folder") : IsLink ? "link" : "file";
}

/// <summary>A folder listing: the real path the server resolved, the entries, and whether it was cut short.</summary>
public sealed record RemoteListing(string Path, IReadOnlyList<RemoteFileEntry> Entries, bool Truncated, bool Missing);

/// <summary>A read-only look at a file's start.</summary>
public sealed record RemotePreview(string Text, long Size, bool Binary, bool Truncated, bool Missing);

/// <summary>
/// Read-only folder browsing over the probe channel (RemoteShell): list a folder, peek at a file.
/// Nothing here writes, moves or deletes anything on the server.
/// </summary>
public static class RemoteFiles
{
    public const int MaxEntries = 3000;
    public const int PreviewBytes = 256 * 1024;

    /// <summary>GNU find for names, types, sizes, times and owners; a plain loop where find has no -printf (busybox).</summary>
    public static string ListLinux(string folder)
    {
        var target = folder.Trim().Length == 0 ? "~" : folder.Trim();
        return $$"""
cd -- {{CommandScript.ShFolder(target)}} 2>/dev/null || { echo NOFOLDER; exit 0; }
printf 'PWD\t%s\n' "$(pwd)"
if find . -maxdepth 0 -printf '' >/dev/null 2>&1; then
  find . -mindepth 1 -maxdepth 1 -printf 'F\t%y\t%Y\t%s\t%TY-%Tm-%Td %TH:%TM\t%u\t%f\n' 2>/dev/null | head -n {{MaxEntries + 1}}
else
  for f in .[!.]* ..?* *; do
    [ -e "$f" ] || [ -L "$f" ] || continue
    t=f; [ -L "$f" ] && t=l; y=f; [ -d "$f" ] && y=d
    printf 'F\t%s\t%s\t%s\t\t\t%s\n' "$t" "$y" "$(wc -c < "$f" 2>/dev/null || echo 0)" "$f"
  done | head -n {{MaxEntries + 1}}
fi
""";
    }

    public static string ListWindows(string folder)
    {
        var target = folder.Trim().Length == 0 ? "~" : folder.Trim();
        var location = target == "~" ? "$HOME" : RemoteShell.PsQuote(target);
        return $$"""
try { Set-Location -LiteralPath {{location}} -ErrorAction Stop } catch { 'NOFOLDER'; return }
"PWD`t$((Get-Location).ProviderPath)"
Get-ChildItem -Force -ErrorAction SilentlyContinue | Select-Object -First {{MaxEntries + 1}} | ForEach-Object {
  $d = if ($_.PSIsContainer) { 'd' } else { 'f' }
  $t = if ($_.LinkType) { 'l' } else { $d }
  $s = if ($_.PSIsContainer) { 0 } else { $_.Length }
  "F`t$t`t$d`t$s`t$($_.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))`t`t$($_.Name)"
}
""";
    }

    public static RemoteListing ParseListing(string output, string requested)
    {
        var entries = new List<RemoteFileEntry>();
        string path = requested;
        bool missing = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line == "NOFOLDER") { missing = true; continue; }
            if (line.StartsWith("PWD\t", StringComparison.Ordinal)) { path = line[4..]; continue; }
            var p = line.Split('\t');
            if (p.Length < 7 || p[0] != "F") continue;
            var name = string.Join('\t', p[6..]); // a tab inside a file name survives
            if (name is "" or "." or "..") continue;
            bool link = p[1] == "l";
            bool folder = p[1] == "d" || (link && p[2] == "d");
            long.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
            entries.Add(new RemoteFileEntry(name, folder, link, size, p[4], p[5]));
        }
        bool truncated = entries.Count > MaxEntries;
        if (truncated) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
        var sorted = entries.OrderByDescending(e => e.IsFolder)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new RemoteListing(path, sorted, truncated, missing);
    }

    /// <summary>First <see cref="PreviewBytes"/> bytes of a file, base64-encoded so any content travels intact.</summary>
    public static string PreviewLinux(string file) => $$"""
f={{RemoteShell.ShQuote(file)}}
[ -f "$f" ] || { echo NOFILE; exit 0; }
printf 'SIZE\t%s\n' "$(wc -c < "$f" 2>/dev/null)"
echo DATA
head -c {{PreviewBytes}} -- "$f" | base64
""";

    public static string PreviewWindows(string file) => $$"""
$f = {{RemoteShell.PsQuote(file)}}
if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { 'NOFILE'; return }
$i = Get-Item -LiteralPath $f -Force
"SIZE`t$($i.Length)"
'DATA'
$s = [IO.File]::Open($i.FullName, 'Open', 'Read', 'ReadWrite')
try { $b = New-Object byte[] ([Math]::Min($i.Length, {{PreviewBytes}})); $n = $s.Read($b, 0, $b.Length); [Convert]::ToBase64String($b, 0, $n) } finally { $s.Dispose() }
""";

    public static RemotePreview ParsePreview(string output)
    {
        long size = 0;
        var data = new StringBuilder();
        bool inData = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!inData)
            {
                if (line == "NOFILE") return new RemotePreview("", 0, false, false, true);
                if (line.StartsWith("SIZE\t", StringComparison.Ordinal)) long.TryParse(line[5..].Trim(), out size);
                else if (line == "DATA") inData = true;
                continue;
            }
            data.Append(line);
        }
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data.ToString()); }
        catch (FormatException) { bytes = []; }
        bool truncated = size > bytes.Length;
        bool binary = LooksBinary(bytes);
        return new RemotePreview(binary ? "" : Encoding.UTF8.GetString(bytes), size, binary, truncated, false);
    }

    public static bool LooksBinary(byte[] bytes)
    {
        int n = Math.Min(bytes.Length, 8000);
        for (int i = 0; i < n; i++) if (bytes[i] == 0) return true;
        return false;
    }

    /// <summary>Windows paths (C:\..., \\server) use backslashes; everything else is POSIX.</summary>
    public static bool IsWindowsPath(string path)
        => path.Length >= 2 && path[1] == ':' || path.StartsWith(@"\\", StringComparison.Ordinal);

    public static string Combine(string folder, string name)
    {
        if (IsWindowsPath(folder)) return folder.TrimEnd('\\') + "\\" + name;
        return folder == "/" ? "/" + name : folder.TrimEnd('/') + "/" + name;
    }

    /// <summary>Parent folder, or null at the top (/, C:\).</summary>
    public static string? Parent(string path)
    {
        if (IsWindowsPath(path))
        {
            var t = path.TrimEnd('\\');
            int i = t.LastIndexOf('\\');
            if (i < 0) return null;
            return i <= 2 && t.Length > 1 && t[1] == ':' ? t[..2] + "\\" : t[..i];
        }
        var p = path.TrimEnd('/');
        if (p.Length == 0) return null;
        int j = p.LastIndexOf('/');
        if (j < 0) return null;
        return j == 0 ? "/" : p[..j];
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[u];
    }

    /// <summary>Site name that looks like a public domain (opens in the browser); folder names don't.</summary>
    public static bool LooksLikeDomain(string name)
        => name.Contains('.') && !name.Contains('/') && !name.Contains(' ') && !name.StartsWith('.') &&
           name.Split('.').All(part => part.Length > 0 && part.All(ch => char.IsLetterOrDigit(ch) || ch == '-')) &&
           name.Split('.')[^1].Any(char.IsLetter);
}
