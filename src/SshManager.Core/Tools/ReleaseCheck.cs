using System.Net.Http;
using System.Text.Json;

namespace SshManager.Core.Tools;

public sealed record ReleaseInfo(Version Version, string Tag, string PageUrl, string? SetupUrl, string Notes);

/// <summary>
/// Notify-only update check against GitHub Releases. Anonymous GET of the latest release; nothing is
/// downloaded or run — the app only offers a link.
/// </summary>
public static class ReleaseCheck
{
    public const string Owner = "rahuljs";
    public const string Repo = "SshManager";
    public static string RepoUrl => $"https://github.com/{Owner}/{Repo}";
    public static string ReleasesUrl => RepoUrl + "/releases";
    private static string LatestApi => $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";

    /// <summary>"v1.2.3", "1.2", "1.2.3-beta" → Version (pre-release suffix ignored); null if not a version.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) t = t[..cut];
        if (!Version.TryParse(t, out var v)) return null;
        // Normalise "1.2" to 1.2.0 so 1.2 == 1.2.0.
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static bool IsNewer(Version latest, Version current)
        => latest > new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    /// <summary>The release file this system installs: the setup on Windows, the .deb on Linux.</summary>
    public static bool IsInstaller(string name, bool windows) => windows
        ? name.StartsWith("SshManager-Setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        : name.EndsWith("_amd64.deb", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses the GitHub "latest release" JSON. Drafts and pre-releases are ignored.</summary>
    public static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;

        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (ParseVersion(tag) is not { } version) return null;
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesUrl : ReleasesUrl;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";

        string? setup = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (IsInstaller(name, OperatingSystem.IsWindows()))
                {
                    setup = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    break;
                }
            }

        // Only github.com links are ever opened.
        if (!page.StartsWith("https://github.com/", StringComparison.Ordinal)) page = ReleasesUrl;
        if (setup is not null && !setup.StartsWith("https://github.com/", StringComparison.Ordinal)) setup = null;
        return new ReleaseInfo(version, tag, page, setup, notes);
    }

    /// <summary>Latest published release, or null when offline, rate-limited or there is none yet.</summary>
    public static async Task<ReleaseInfo?> GetLatestAsync(Version current, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"SshManager/{current.ToString(3)}");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.GetAsync(LatestApi, ct);
            if (!response.IsSuccessStatusCode) return null;
            return Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }
}
