using SshManager.Core.Config;
using SshManager.Core.Keys;
using SshManager.Core.Tools;

namespace SshManager.Core.Tests;

public class LinuxSupportTests
{
    [Theory]
    [InlineData("ubuntu:GNOME", "gnome-terminal")]
    [InlineData("KDE", "konsole")]
    [InlineData("XFCE", "xfce4-terminal")]
    [InlineData(null, "gnome-terminal")]
    public void Terminal_prefers_the_desktops_own(string? desktop, string expected)
        => Assert.Equal("/usr/bin/" + expected, LinuxTerminal.Choose("web1", desktop, p => "/usr/bin/" + p)!.Value.Path);

    [Fact]
    public void Terminal_falls_back_to_what_is_installed()
    {
        var t = LinuxTerminal.Choose("web1", "ubuntu:GNOME", p => p == "xterm" ? "/usr/bin/xterm" : null);
        Assert.Equal(["-T", "web1", "-e"], t!.Value.Options);
        Assert.Null(LinuxTerminal.Choose("web1", null, _ => null));
    }

    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("$(id) `x` \"y\"", "'$(id) `x` \"y\"'")]
    [InlineData("it's", "'it'\\''s'")]
    public void Quote_keeps_the_shell_from_reading_the_text(string text, string expected) => Assert.Equal(expected, LinuxTerminal.Quote(text));

    [Fact]
    public void Script_deletes_itself_first_and_uses_unix_line_endings()
    {
        var script = LinuxTerminal.BuildScript("echo a\r\necho b\r\n");
        Assert.StartsWith("#!/bin/bash\nrm -f -- \"$0\"\n", script);
        Assert.DoesNotContain('\r', script);
    }

    [Theory]
    [InlineData("SshManager-Setup-1.2.0.exe", true, true)]
    [InlineData("SshManager-Setup-1.2.0.exe", false, false)]
    [InlineData("sshmanager_1.2.0_amd64.deb", false, true)]
    [InlineData("sshmanager_1.2.0_amd64.deb", true, false)]
    [InlineData("SHA256SUMS.txt", false, false)]
    public void Update_link_points_to_this_systems_installer(string file, bool windows, bool expected)
        => Assert.Equal(expected, ReleaseCheck.IsInstaller(file, windows));

    [Fact]
    public void Saved_password_index_remembers_names_only()
    {
        var path = Path.Combine(Path.GetTempPath(), "sshm-" + Guid.NewGuid().ToString("N"), "saved.txt");
        try
        {
            var index = new SavedPasswordIndex(path);
            Assert.False(index.Contains("SshManager:ssh/web1"));
            index.Add("SshManager:ssh/web1");
            Assert.True(new SavedPasswordIndex(path).Contains("SshManager:ssh/web1"));
            index.Remove("SshManager:ssh/web1");
            Assert.False(index.Contains("SshManager:ssh/web1"));
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    // The tests below check Unix file modes, so they only do something on Linux (CI runs them there).

    [Fact]
    public void Open_key_file_is_reported_and_fixed()
    {
        if (OperatingSystem.IsWindows()) return;
        var file = Path.GetTempFileName();
        try
        {
            File.SetUnixFileMode(file, (UnixFileMode)Convert.ToInt32("644", 8));
            Assert.Equal(2, KeyPermissions.FindProblems(file).Count);
            KeyPermissions.RestrictToCurrentUser(file);
            Assert.Empty(KeyPermissions.FindProblems(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Saving_keeps_a_linked_config_linked_and_its_mode()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("sshm-").FullName;
        try
        {
            var real = Path.Combine(dir, "real");
            var link = Path.Combine(dir, "config");
            File.WriteAllText(real, "Host web1\n    HostName 192.0.2.1\n");
            File.SetUnixFileMode(real, (UnixFileMode)Convert.ToInt32("640", 8));
            File.CreateSymbolicLink(link, real);
            var service = new ConfigFileService(link);
            var doc = service.Load();
            doc.AddHost("web2", null).Set("HostName", "192.0.2.2", doc.NewLine);
            var result = await service.SaveAsync(doc, new OpenSshCli(), new BackupService());
            Assert.True(result.Success, result.Error);
            Assert.Equal(real, File.ResolveLinkTarget(link, true)!.FullName);
            Assert.Contains("web2", File.ReadAllText(real));
            Assert.Equal((UnixFileMode)Convert.ToInt32("640", 8), File.GetUnixFileMode(real));

            var fresh = new ConfigFileService(Path.Combine(dir, "new", "config"));
            var empty = fresh.Load();
            empty.AddHost("web3", null).Set("HostName", "192.0.2.3", empty.NewLine);
            Assert.True((await fresh.SaveAsync(empty, new OpenSshCli(), new BackupService())).Success);
            Assert.Equal((UnixFileMode)Convert.ToInt32("600", 8), File.GetUnixFileMode(fresh.ConfigPath));
            Assert.DoesNotContain('\r', File.ReadAllText(fresh.ConfigPath));
        }
        finally { Directory.Delete(dir, true); }
    }
}
