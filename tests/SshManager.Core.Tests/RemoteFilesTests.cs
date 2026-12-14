using System.Text;
using SshManager.Core.Remote;
using SshManager.Core.State;
using Xunit;

namespace SshManager.Core.Tests;

public class RemoteFilesTests
{
    [Fact]
    public void ParseListing_reads_folders_files_links_and_sorts_folders_first()
    {
        var output = "PWD\t/home/site/www\n" +
                     "F\tf\tf\t1536\t2026-12-01 10:22\tsite\tindex.php\n" +
                     "F\td\td\t4096\t2026-11-30 09:00\tsite\twp-content\n" +
                     "F\tl\td\t12\t2026-11-30 09:00\troot\tlogs\n" +
                     "F\tl\tf\t9\t2026-11-30 09:00\troot\t.env.link\n" +
                     "F\tf\tf\t10\t2026-11-30 09:00\tsite\tweird\tname.txt\n" +
                     "garbage line\n";
        var l = RemoteFiles.ParseListing(output, "~/www");

        Assert.Equal("/home/site/www", l.Path);
        Assert.False(l.Missing);
        Assert.False(l.Truncated);
        Assert.Equal(["logs", "wp-content", ".env.link", "index.php", "weird\tname.txt"], l.Entries.Select(e => e.Name));
        var logs = l.Entries[0];
        Assert.True(logs.IsFolder);
        Assert.True(logs.IsLink);
        Assert.Equal("folder link", logs.Kind);
        var index = l.Entries.Single(e => e.Name == "index.php");
        Assert.Equal(1536, index.Size);
        Assert.Equal("1.5 KB", index.SizeText);
        Assert.Equal("site", index.Owner);
        Assert.Equal("2026-12-01 10:22", index.Modified);
    }

    [Fact]
    public void ParseListing_flags_missing_folder_and_truncation()
    {
        Assert.True(RemoteFiles.ParseListing("NOFOLDER\n", "/nope").Missing);

        var sb = new StringBuilder("PWD\t/big\n");
        for (int i = 0; i <= RemoteFiles.MaxEntries; i++) sb.Append($"F\tf\tf\t1\t\t\tfile{i}\n");
        var l = RemoteFiles.ParseListing(sb.ToString(), "/big");
        Assert.True(l.Truncated);
        Assert.Equal(RemoteFiles.MaxEntries, l.Entries.Count);
    }

    [Fact]
    public void ParsePreview_decodes_text_and_detects_binary()
    {
        var text = "<?php echo 'héllo';\n";
        var p = RemoteFiles.ParsePreview($"SIZE\t999999\nDATA\n{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\n");
        Assert.Equal(text, p.Text);
        Assert.False(p.Binary);
        Assert.True(p.Truncated);
        Assert.Equal(999999, p.Size);

        var bin = RemoteFiles.ParsePreview($"SIZE\t4\nDATA\n{Convert.ToBase64String(new byte[] { 0x89, 0x50, 0x00, 0x47 })}\n");
        Assert.True(bin.Binary);
        Assert.False(bin.Truncated);

        Assert.True(RemoteFiles.ParsePreview("NOFILE\n").Missing);
    }

    [Theory]
    [InlineData("/var/www/site", "/var/www")]
    [InlineData("/var", "/")]
    [InlineData("/", null)]
    [InlineData(@"C:\inetpub\wwwroot", @"C:\inetpub")]
    [InlineData(@"C:\inetpub", @"C:\")]
    [InlineData(@"C:\", null)]
    public void Parent_goes_up_one_level(string path, string? parent) => Assert.Equal(parent, RemoteFiles.Parent(path));

    [Theory]
    [InlineData("/var/www", "a b", "/var/www/a b")]
    [InlineData("/", "etc", "/etc")]
    [InlineData(@"C:\inetpub\", "wwwroot", @"C:\inetpub\wwwroot")]
    public void Combine_joins_paths(string folder, string name, string expected) => Assert.Equal(expected, RemoteFiles.Combine(folder, name));

    [Theory]
    [InlineData("example.org", true)]
    [InlineData("shop.example.co.uk", true)]
    [InlineData("public_html", false)]
    [InlineData("www", false)]
    [InlineData("1.2.3.4", false)]
    [InlineData("my site.com", false)]
    public void LooksLikeDomain(string name, bool expected) => Assert.Equal(expected, RemoteFiles.LooksLikeDomain(name));

    [Fact]
    public void Scripts_quote_the_folder_and_never_change_anything()
    {
        var linux = RemoteFiles.ListLinux("/home/o'brien/www");
        Assert.Contains("cd -- '/home/o'\\''brien/www'", linux);
        Assert.Contains("cd -- ~ ", RemoteFiles.ListLinux(""));
        Assert.Contains("cd -- ~/'www' ", RemoteFiles.ListLinux("~/www"));
        Assert.Contains("Set-Location -LiteralPath 'C:\\it''s'", RemoteFiles.ListWindows("C:\\it's"));
        Assert.Contains("f='/etc/x'\\''y'", RemoteFiles.PreviewLinux("/etc/x'y"));

        foreach (var script in new[] { linux, RemoteFiles.ListWindows("C:\\x"), RemoteFiles.PreviewLinux("/a"), RemoteFiles.PreviewWindows("C:\\a") })
            foreach (var word in new[] { "rm ", "mv ", "> ", "Remove-Item", "Set-Content", "chmod", "chown" })
                Assert.DoesNotContain(word, script);
    }

    [Fact]
    public void FormatSize_uses_readable_units()
    {
        Assert.Equal("0 B", RemoteFiles.FormatSize(0));
        Assert.Equal("1023 B", RemoteFiles.FormatSize(1023));
        Assert.Equal("12 MB", RemoteFiles.FormatSize(12L * 1024 * 1024));
    }

    [Fact]
    public void SiteScans_survive_reload_and_follow_renames()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sshm-state-{Guid.NewGuid():N}.json");
        try
        {
            var store = new AppStateStore(path);
            var state = new AppState();
            state.SiteScans["Shop-N"] = new SiteScan { When = new DateTime(2026, 12, 14), Sites = [new SiteEntry { Name = "example.org", Folder = "/home/v/public_html" }] };
            store.Save(state);

            var loaded = store.Load();
            Assert.True(loaded.SiteScans.ContainsKey("shop-n")); // case-insensitive after load
            loaded.RenameAlias("Shop-N", "shop-main");
            Assert.Equal("example.org", loaded.SiteScans["shop-main"].Sites[0].Name);
            Assert.False(loaded.SiteScans.ContainsKey("Shop-N"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
