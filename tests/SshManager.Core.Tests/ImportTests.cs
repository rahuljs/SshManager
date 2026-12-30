using SshManager.Core.Config;
using SshManager.Core.Import;

namespace SshManager.Core.Tests;

public class ImportTests
{
    private static Dictionary<string, object?> Values(params (string, object?)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void Ssh_session_maps_name_user_port_and_key()
    {
        var s = PuttyImporter.Map("My%20Server",
            Values(("Protocol", "ssh"), ("HostName", "admin@10.0.0.5"), ("PortNumber", 2222), ("PublicKeyFile", @"C:\keys\work.ppk")));

        Assert.NotNull(s);
        Assert.Equal("My Server", s.SessionName);
        Assert.Equal("10.0.0.5", s.HostName);
        Assert.Equal("admin", s.User);
        Assert.Equal(2222, s.Port);
        Assert.True(s.UsesPuttyKey);
        Assert.Equal("My-Server", PuttyImporter.SuggestAlias(s.SessionName));
    }

    [Fact]
    public void Default_settings_telnet_and_hostless_sessions_are_skipped()
    {
        Assert.Null(PuttyImporter.Map("Default%20Settings", Values(("HostName", "x"))));
        Assert.Null(PuttyImporter.Map("t", Values(("Protocol", "telnet"), ("HostName", "x"))));
        Assert.Null(PuttyImporter.Map("e", Values(("Protocol", "ssh"), ("HostName", ""))));
    }

    [Fact]
    public void Imported_host_text_is_what_ssh_expects()
    {
        var doc = SshConfigDocument.Parse("Host a\n    HostName x\n");
        var s = new PuttySession("web", "web.example.com", "deploy", 22, null);
        PuttyImporter.AddToDocument(doc, s, "web", "~/.ssh/id_ed25519");
        Assert.Equal("Host a\n    HostName x\n\n# group: PuTTY\nHost web\n    HostName web.example.com\n    User deploy\n    IdentityFile ~/.ssh/id_ed25519\n",
            doc.ToText());
    }

    [Fact]
    public void Ppk_key_resolves_to_converted_openssh_key_only_if_present()
    {
        if (!OperatingSystem.IsWindows()) return; // PuTTY import is Windows-only
        var dir = Path.Combine(Path.GetTempPath(), "sshm-ppk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var s = new PuttySession("x", "h", null, 22, @"C:\somewhere\work.ppk");
        Assert.Null(PuttyImporter.ResolveKey(s, dir));
        File.WriteAllText(Path.Combine(dir, "work"), "");
        Assert.Equal("~/.ssh/work", PuttyImporter.ResolveKey(s, dir));
        Directory.Delete(dir, true);
    }
}
