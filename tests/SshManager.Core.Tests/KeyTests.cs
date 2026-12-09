using System.Diagnostics;
using SshManager.Core.Keys;
using SshManager.Core.Tools;

namespace SshManager.Core.Tests;

public class KeyTests
{
    [Theory]
    [InlineData("256 SHA256:abcDEF123 rahul@pc (ED25519)", 256, "SHA256:abcDEF123", "rahul@pc", "ED25519")]
    [InlineData("4096 SHA256:xyz no comment (RSA)\n", 4096, "SHA256:xyz", "", "RSA")]
    [InlineData("3072 SHA256:q my work key (laptop) (RSA)", 3072, "SHA256:q", "my work key (laptop)", "RSA")]
    public void Fingerprint_lines_parse(string line, int bits, string hash, string comment, string type)
    {
        var fp = Fingerprint.Parse(line);
        Assert.NotNull(fp);
        Assert.Equal(bits, fp.Bits);
        Assert.Equal(hash, fp.Hash);
        Assert.Equal(comment, fp.Comment);
        Assert.Equal(type, fp.Type);
    }

    [Fact]
    public void Install_script_quotes_the_key_and_is_idempotent()
    {
        var script = KeyService.BuildInstallScript("ssh-ed25519 AAAA it's me");
        Assert.Contains("KEY='ssh-ed25519 AAAA it'\\''s me'", script);
        Assert.Contains("grep -qxF \"$KEY\"", script);
        Assert.DoesNotContain("\r", script); // remote shell needs LF
    }

    [Fact]
    public void Generate_args_never_pass_a_passphrase_except_empty()
    {
        var withPrompt = KeyService.GenerateArgs("k", "ed25519", "c", emptyPassphrase: false);
        Assert.DoesNotContain("-N", withPrompt);
        var silent = KeyService.GenerateArgs("k", "rsa", "c", emptyPassphrase: true);
        Assert.Equal(["-t", "rsa", "-b", "4096", "-f", "k", "-C", "c", "-N", ""], silent);
    }

    [Fact]
    public async Task Generate_list_rebuild_and_permissions_in_a_scratch_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sshm-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new KeyService(new OpenSshCli(), dir);
            Assert.Null(KeyService.ValidateName("test_key", dir));

            var result = await service.GenerateAsync("test_key", "ed25519", "unit@test");
            Assert.True(result.Success, result.Message);
            Assert.NotNull(KeyService.ValidateName("test_key", dir)); // now taken

            var keys = await service.ListAsync();
            var key = Assert.Single(keys);
            Assert.Equal("ED25519", key.Type);
            Assert.Equal(false, key.HasPassphrase);
            Assert.StartsWith("SHA256:", key.Fingerprint);
            Assert.Equal("unit@test", key.Comment);

            File.Delete(key.PublicPath);
            Assert.True(await service.RebuildPublicAsync(key with { HasPublic = false }));
            Assert.StartsWith("ssh-ed25519 ", File.ReadAllText(key.PublicPath));

            if (OperatingSystem.IsWindows())
            {
                // Grant "Users" read access, check it is flagged, then fix it with icacls.
                Run("icacls.exe", key.PrivatePath, "/grant", "*S-1-5-32-545:R");
                Assert.NotEmpty(KeyPermissions.FindProblems(key.PrivatePath));
                KeyPermissions.RestrictToCurrentUser(key.PrivatePath);
                Assert.Empty(KeyPermissions.FindProblems(key.PrivatePath));

                // ssh-keygen (which applies OpenSSH's own permission check) still reads the key.
                var check = await new OpenSshCli().RunAsync(new OpenSshCli().SshKeygenPath, ["-y", "-P", "", "-f", key.PrivatePath], TimeSpan.FromSeconds(10));
                Assert.True(check.Success, check.Message);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}
