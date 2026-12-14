using System.Text;
using System.Text.RegularExpressions;
using SshManager.Core.Remote;
using SshManager.Core.State;

namespace SshManager.Core.Tests;

public class CommandScriptTests
{
    [Fact]
    public void Linux_command_travels_base64_so_quotes_and_percent_survive_cmd_and_ssh()
    {
        const string command = "echo \"it's 100% $HOME\" | grep -c it && ls 'a b'";
        var remote = CommandScript.RemoteCommand("/var/www/shop", command, windows: false, inApp: true);

        Assert.DoesNotContain('"', remote);   // safe inside the terminal .cmd file
        Assert.DoesNotContain('%', remote);
        var b64 = Regex.Match(remote, @"echo ([A-Za-z0-9+/=]+) \| base64 -d").Groups[1].Value;
        var body = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        Assert.Equal("cd -- '/var/www/shop' || exit 97\n" + command + "\n", body);
        Assert.EndsWith("</dev/null 2>&1'", remote);
    }

    [Fact]
    public void Terminal_version_keeps_stdin_for_prompts()
        => Assert.DoesNotContain("/dev/null", CommandScript.RemoteCommand("", "sudo systemctl restart nginx", false, inApp: false));

    [Theory]
    [InlineData("", "")]
    [InlineData("~", "cd -- ~ || exit 97\n")]
    [InlineData("~/public_html", "cd -- ~/'public_html' || exit 97\n")]
    [InlineData("/home/o'neil/site", "cd -- '/home/o'\\''neil/site' || exit 97\n")]
    public void Folder_is_quoted_but_home_still_expands(string folder, string expectedCd)
        => Assert.Equal(expectedCd + "pwd\n", CommandScript.Body(folder, "pwd", windows: false));

    [Fact]
    public void Windows_uses_an_encoded_powershell_command()
    {
        var remote = CommandScript.RemoteCommand(@"C:\inetpub\site", "dir", windows: true, inApp: true);
        Assert.StartsWith("powershell -NoProfile -NonInteractive -EncodedCommand ", remote);
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(remote.Split(' ')[^1]));
        Assert.Contains(@"Set-Location -LiteralPath 'C:\inetpub\site'", script);
    }

    [Theory]
    [InlineData("rm -rf storage/cache", true)]
    [InlineData("php artisan migrate:fresh", true)]
    [InlineData("git reset --hard origin/main", true)]
    [InlineData("sudo reboot", true)]
    [InlineData("git pull --ff-only", false)]
    [InlineData("php artisan optimize:clear", false)]
    [InlineData("du -sh .", false)]
    public void Risky_commands_are_confirmed(string command, bool risky) => Assert.Equal(risky, CommandScript.LooksRisky(command));

    [Theory]
    [InlineData("sudo systemctl restart nginx", true)]
    [InlineData("cd x && nano .env", true)]
    [InlineData("tail -f storage/logs/laravel.log", true)]
    [InlineData("tail -n 50 storage/logs/laravel.log", false)]
    [InlineData("git status", false)]
    public void Interactive_commands_suggest_a_terminal(string command, bool terminal) => Assert.Equal(terminal, CommandScript.NeedsTerminal(command));
}

public class SitesProbeTests
{
    [Fact]
    public void Config_names_win_and_folders_are_deduplicated()
    {
        var output = string.Join("\n",
            "SITE\t\t/var/www/shop\tgit,laravel\tdir",
            "SITE\tshop.example.com\t/var/www/shop\tgit,laravel\tnginx",
            "SITE\t\t/home/web/domains/blog.example.org/public_html\twordpress\tdir",
            "garbage line",
            "SITE\t\t\t\tdir");
        var sites = SitesProbe.Parse(output);

        Assert.Equal(2, sites.Count);
        Assert.Equal(("blog.example.org", "dir"), (sites[0].Name, sites[0].Source));
        Assert.Equal(("shop.example.com", "nginx"), (sites[1].Name, sites[1].Source));
        Assert.Equal(["git", "laravel"], sites[1].Kinds);
    }

    [Fact]
    public void Owner_and_shared_domains_are_kept()
    {
        var output = string.Join("\n",
            "SITE\tshop.example\t/home/web/public_html\tgit,laravel\tcpanel\tweb",
            "SITE\tschools.shop.example\t/home/web/public_html\tgit,laravel\tcpanel\tweb",
            "SITE\t\t/home/web/public_html\tgit,laravel\tdir\tweb",
            "SITE\tshop.example\t/home/web/public_html\tgit,laravel\tnginx\tweb");
        var site = Assert.Single(SitesProbe.Parse(output));
        Assert.Equal(("shop.example", "web"), (site.Name, site.Owner));
        Assert.Equal(["schools.shop.example"], site.Aliases);
    }

    [Theory]
    [InlineData("shop.example.com", "shop.example.com")]
    [InlineData("*.example.com", "example.com")]
    [InlineData("My Site!", "My-Site")]
    [InlineData("***", "site")]
    public void Site_names_become_valid_host_aliases(string name, string alias) => Assert.Equal(alias, SitesProbe.AliasFor(name));

    [Theory]
    [InlineData("/var/www/blog", "blog")]
    [InlineData("/home/u/public_html", "u")]
    [InlineData("/var/www/vhosts/example.com/httpdocs", "example.com")]
    [InlineData(@"C:\inetpub\wwwroot", "inetpub")]
    public void Names_come_from_the_folder(string folder, string name) => Assert.Equal(name, SitesProbe.NameFromFolder(folder));

    [Fact]
    public void Suggestions_follow_the_site_type()
    {
        var laravel = CommandTemplates.For(["git", "laravel"], windows: false).Select(s => s.Command).ToList();
        Assert.Contains("git pull --ff-only", laravel);
        Assert.Contains("php artisan optimize:clear", laravel);
        Assert.True(CommandTemplates.For(["laravel"], false).Single(s => s.Command.Contains("migrate")).Risky);
        Assert.DoesNotContain(CommandTemplates.For([], false), s => s.Command.StartsWith("git"));
    }
}

public class ConnectCommandTests
{
    [Fact]
    public void Start_folder_is_used_only_when_set()
    {
        Assert.Null(CommandScript.ConnectCommand(null, false));
        Assert.Null(CommandScript.ConnectCommand(" ~ ", false));
        var remote = CommandScript.ConnectCommand("/home/site", false)!;
        Assert.DoesNotContain('"', remote); // goes through wt / cmd
        var body = Encoding.UTF8.GetString(Convert.FromBase64String(Regex.Match(remote, @"echo ([A-Za-z0-9+/=]+) \|").Groups[1].Value));
        Assert.StartsWith("cd -- '/home/site' 2>/dev/null ||", body);
        Assert.Contains("exec \"${SHELL:-/bin/bash}\" -l", body);
    }
}

public class ShellEntryTests
{
    [Theory]
    [InlineData("webapp", "/home/webapp/www/", "webapp-www")]
    [InlineData("web1", "~", "web1-shell")]
    [InlineData("web1", "/var/www/shop.example.com", "web1-shop.example.com")]
    public void Entry_is_named_after_the_folder(string alias, string folder, string expected)
        => Assert.Equal(expected, CommandScript.ShellEntryAlias(alias, folder));

    [Fact]
    public void Percent_is_escaped_for_ssh_config_tokens()
    {
        var rc = CommandScript.ShellEntryCommand("/srv/100%site");
        Assert.Contains("cd -- '/srv/100%%site'", rc);
        Assert.EndsWith("exec $SHELL -l", rc);
    }
}

public class CommandStateTests
{
    [Fact]
    public void Sites_and_commands_follow_a_host_rename_and_survive_a_reload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sshm-state-{Guid.NewGuid():N}.json");
        try
        {
            var store = new AppStateStore(path);
            var state = new AppState();
            state.SitesFor("web1").Add(new SiteEntry { Name = "shop", Folder = "/var/www/shop" });
            state.CommandsFor("web1").Add(new SavedCommand { Name = "Deploy", Command = "git pull", Folder = "/var/www/shop" });
            state.RenameAlias("web1", "web-prod");
            store.Save(state);

            var loaded = store.Load();
            Assert.Equal("shop", loaded.SitesFor("WEB-PROD").Single().Name); // case-insensitive after reload
            Assert.Equal("git pull", loaded.CommandsFor("web-prod").Single().Command);
            Assert.Empty(loaded.SitesFor("web1"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
