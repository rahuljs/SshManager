using SshManager.Core.Keys;
using SshManager.Core.Remote;
using SshManager.Core.Tools;

namespace SshManager.Core.Tests;

public class AskPassTests
{
    [Theory]
    [InlineData("deploy@203.0.113.5's password: ", PromptKind.Password)]
    [InlineData("Password: ", PromptKind.Password)]
    [InlineData("(deploy@203.0.113.5) Password:", PromptKind.Password)]
    [InlineData("Enter passphrase for key 'C:\\Users\\me/.ssh/id_ed25519': ", PromptKind.Other)]
    [InlineData("Verification code: ", PromptKind.Other)]
    [InlineData("The authenticity of host '203.0.113.5' can't be established.\nAre you sure you want to continue connecting (yes/no/[fingerprint])? ", PromptKind.HostKey)]
    public void Prompts_are_classified(string prompt, PromptKind kind) => Assert.Equal(kind, AskPass.Classify(prompt));

    [Fact]
    public void Only_password_prompts_get_the_password()
    {
        string? Read(string alias) => alias == "web1" ? "s3cret" : null;
        Assert.Equal("s3cret", AskPass.Answer("web1's password: ", "web1", false, Read, null));
        Assert.Null(AskPass.Answer("Enter passphrase for key: ", "web1", true, Read, _ => true));
    }

    [Fact]
    public void Unknown_host_keys_are_never_accepted_in_the_background()
    {
        const string prompt = "Are you sure you want to continue connecting (yes/no/[fingerprint])?";
        Assert.Null(AskPass.Answer(prompt, "web1", interactive: false, _ => "x", _ => true));
        Assert.Equal("yes", AskPass.Answer(prompt, "web1", interactive: true, _ => "x", _ => true));
        Assert.Null(AskPass.Answer(prompt, "web1", interactive: true, _ => "x", _ => false));
    }

    [Fact]
    public void Password_never_goes_on_the_command_line_or_environment()
    {
        var cli = new OpenSshCli { AskPassProgram = @"C:\app\SshManager.exe", HasSavedPassword = a => a == "web1" };
        var (args, env) = cli.LoginFor("web1");
        Assert.Contains("BatchMode=no", args);
        Assert.Contains("NumberOfPasswordPrompts=1", args);
        Assert.Equal("force", env!["SSH_ASKPASS_REQUIRE"]);
        Assert.Equal("web1", env[AskPass.AliasVariable]);
        Assert.DoesNotContain(env.Values, v => v.Contains("s3cret"));

        var (keyArgs, keyEnv) = cli.LoginFor("other");
        Assert.Contains("BatchMode=yes", keyArgs);
        Assert.Contains("RemoteCommand=none", keyArgs); // a host's RemoteCommand must not break the app's own commands
        Assert.Contains("RemoteCommand=none", args);
        Assert.Null(keyEnv);
        Assert.Equal("", cli.TerminalEnvironmentLines("other"));
        Assert.Contains(OperatingSystem.IsWindows() ? "set \"SSH_ASKPASS_REQUIRE=force\"" : "export SSH_ASKPASS_REQUIRE='force'", cli.TerminalEnvironmentLines("web1"));
    }
}

public class CredentialStoreTests
{
    // A private prefix so the test never sees or touches the app's real saved passwords.
    private static readonly string Prefix = $"SshManagerTest-{Guid.NewGuid():N}:";

    [Fact]
    public void Save_read_rename_delete_round_trip()
    {
        if (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("SSHMANAGER_TEST_KEYRING") != "1") return; // Linux: needs an unlocked keyring
        try
        {
            Assert.False(CredentialStore.Exists("Web1", Prefix));
            CredentialStore.Save("Web1", "pä$$ wörd 🔑", Prefix);
            Assert.Equal("pä$$ wörd 🔑", CredentialStore.Read("web1", Prefix)); // alias lookup ignores case

            CredentialStore.Rename("web1", "web-prod", Prefix);
            Assert.Null(CredentialStore.Read("web1", Prefix));
            Assert.Equal("pä$$ wörd 🔑", CredentialStore.Read("web-prod", Prefix));

            Assert.True(CredentialStore.Delete("web-prod", Prefix));
            Assert.False(CredentialStore.Exists("web-prod", Prefix));
        }
        finally
        {
            CredentialStore.Delete("web1", Prefix);
            CredentialStore.Delete("web-prod", Prefix);
        }
    }
}

public class KeyLoginSetupTests
{
    private static readonly string Ssh = OperatingSystem.IsWindows() ? @"C:\Users\me\.ssh" : "/home/me/.ssh";
    private static string InSsh(string name) => Path.Combine(Ssh, name);

    [Fact]
    public void Uses_the_hosts_existing_key()
    {
        var files = new HashSet<string> { InSsh("work"), InSsh("work.pub") };
        var c = KeyLoginSetup.Choose("~/.ssh/work", Ssh, files.Contains);
        Assert.Equal((InSsh("work"), false, false), (c.PrivatePath, c.Generate, c.RebuildPublic));
    }

    [Fact]
    public void Creates_a_missing_identity_file_where_the_config_expects_it()
    {
        var c = KeyLoginSetup.Choose("~/.ssh/id_web1", Ssh, _ => false);
        Assert.True(c.Generate);
        Assert.Equal("id_web1", c.Name);
    }

    [Fact]
    public void Defaults_to_id_ed25519_which_ssh_tries_by_itself()
    {
        var created = KeyLoginSetup.Choose(null, Ssh, _ => false);
        Assert.Equal(("id_ed25519", true), (created.Name, created.Generate));

        var existing = KeyLoginSetup.Choose("", Ssh, p => p == InSsh("id_ed25519"));
        Assert.Equal((false, true), (existing.Generate, existing.RebuildPublic)); // .pub missing → rebuilt
    }

    [Fact]
    public void Missing_key_outside_ssh_folder_is_a_problem_not_a_guess()
        => Assert.NotNull(KeyLoginSetup.Choose(OperatingSystem.IsWindows() ? @"D:\keys\prod.pem" : "/mnt/keys/prod.pem", Ssh, _ => false).Problem);
}

public class LoginProblemTests
{
    [Fact]
    public void Password_servers_get_a_clear_next_step()
    {
        Assert.Contains("Set up key login", RemoteShell.LoginProblem("u@h: Permission denied (publickey,password).", savedPassword: false));
        Assert.Contains("rejected the saved password", RemoteShell.LoginProblem("u@h: Permission denied (publickey,password).", savedPassword: true));
        Assert.Contains("Connect once", RemoteShell.LoginProblem("Host key verification failed.", false));
        Assert.Contains("changed", RemoteShell.LoginProblem("@@@@@@@@@@@@\n@    WARNING: REMOTE HOST IDENTIFICATION HAS CHANGED!     @\n", false));
        Assert.Null(RemoteShell.LoginProblem("Connection timed out", false));
    }
}
