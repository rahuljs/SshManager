using SshManager.Core.Tools;

namespace SshManager.Core.Tests;

public class ReleaseCheckTests
{
    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2.0.1-beta.1", "2.0.1")]
    [InlineData("1.0.0+abc123", "1.0.0")]
    public void Versions_parse(string text, string expected) => Assert.Equal(Version.Parse(expected), ReleaseCheck.ParseVersion(text));

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData(null)]
    public void Non_versions_are_rejected(string? text) => Assert.Null(ReleaseCheck.ParseVersion(text));

    [Fact]
    public void Only_strictly_newer_counts()
    {
        Assert.True(ReleaseCheck.IsNewer(new Version(1, 0, 1), new Version(1, 0, 0)));
        Assert.True(ReleaseCheck.IsNewer(new Version(1, 10, 0), new Version(1, 9, 9)));
        Assert.False(ReleaseCheck.IsNewer(new Version(1, 0, 0), new Version(1, 0, 0, 0)));
        Assert.False(ReleaseCheck.IsNewer(new Version(0, 9, 0), new Version(1, 0, 0)));
    }

    private const string Json = """
        {
          "tag_name": "v1.1.0", "draft": false, "prerelease": false,
          "html_url": "https://github.com/rahuljs/SshManager/releases/tag/v1.1.0",
          "body": "## What's changed",
          "assets": [
            { "name": "SshManager-1.1.0-portable-win-x64.zip", "browser_download_url": "https://github.com/rahuljs/SshManager/releases/download/v1.1.0/SshManager-1.1.0-portable-win-x64.zip" },
            { "name": "SshManager-Setup-1.1.0.exe", "browser_download_url": "https://github.com/rahuljs/SshManager/releases/download/v1.1.0/SshManager-Setup-1.1.0.exe" },
            { "name": "sshmanager_1.1.0_amd64.deb", "browser_download_url": "https://github.com/rahuljs/SshManager/releases/download/v1.1.0/sshmanager_1.1.0_amd64.deb" }
          ]
        }
        """;

    [Fact]
    public void Release_json_gives_version_page_and_setup()
    {
        var r = ReleaseCheck.Parse(Json)!;
        Assert.Equal(new Version(1, 1, 0), r.Version);
        Assert.EndsWith("/releases/tag/v1.1.0", r.PageUrl);
        Assert.EndsWith(OperatingSystem.IsWindows() ? "/SshManager-Setup-1.1.0.exe" : "/sshmanager_1.1.0_amd64.deb", r.SetupUrl);
    }

    [Fact]
    public void Drafts_prereleases_and_foreign_links_are_ignored()
    {
        Assert.Null(ReleaseCheck.Parse(Json.Replace("\"prerelease\": false", "\"prerelease\": true")));
        var r = ReleaseCheck.Parse(Json.Replace("https://github.com/rahuljs/SshManager/releases/download", "https://evil.example/x"))!;
        Assert.Null(r.SetupUrl); // only github.com links are opened
        Assert.Null(ReleaseCheck.Parse("""{ "message": "Not Found" }"""));
    }
}
