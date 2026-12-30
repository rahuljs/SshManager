using SshManager.Core.Config;
using SshManager.Core.Remote;
using SshManager.Core.State;
using SshManager.Core.Transfer;
using SshManager.Core.Tunnels;

namespace SshManager.Core.Tests;

public class TransferTests
{
    private static readonly string Ssh = OperatingSystem.IsWindows() ? @"C:\Users\someone\.ssh" : "/home/someone/.ssh";
    private static readonly string Config = "# group: Shop\r\n# main server\r\nHost web www\r\n\tHostName = 203.0.113.5\r\n    User deploy\r\n    IdentityFile " + Path.Combine(Ssh, "id_web") + "\r\n\r\nHost db\r\n    HostName 203.0.113.6";

    private static AppState State()
    {
        var s = new AppState();
        s.ToggleFavorite("web");
        s.DeviceTypes["web"] = "Linux";
        s.StartFolders["web"] = "/var/www/shop";
        s.SitesFor("web").Add(new SiteEntry { Name = "shop", Folder = "/var/www/shop", Owner = "deploy" });
        s.CommandsFor("web").Add(new SavedCommand { Name = "Status", Command = "git status", Folder = "/var/www/shop" });
        s.Tunnels.Add(new TunnelSpec { Alias = "web", Name = "db", LocalForwards = ["3307 localhost:3306"] });
        return s;
    }

    private static ConfigBlock Block(string config) => SshConfigDocument.Parse(config).Blocks[0];
    private static ImportEntry One(string config) => Assert.Single(HostImporter.Read(config).Entries);

    [Fact]
    public void Json_round_trip_keeps_hosts_and_extras()
    {
        var doc = SshConfigDocument.Parse(Config);
        var file = HostImporter.Read(HostExporter.ToJson(doc.Blocks, State(), Ssh, new ExportOptions(), DateTime.Now));

        Assert.Equal(["web www", "db"], file.Entries.Select(e => e.Block.Patterns));
        var web = file.Entries[0];
        Assert.Equal("Shop", web.Block.Group);
        Assert.Equal(ImportStatus.Same, HostImporter.Compare(web.Block, doc.Blocks[0], Ssh));
        Assert.Contains(web.Block.LeadingComments, l => l.Raw == "# main server");
        Assert.Empty(web.Risks);
        Assert.True(file.Entries[1].Extras.IsEmpty);

        var target = new AppState();
        web.Extras.MergeInto(target, "web");
        Assert.True(target.IsFavorite("web"));
        Assert.Equal("/var/www/shop", target.StartFolders["web"]);
        Assert.Equal("git status", Assert.Single(target.Commands["web"]).Command);
        Assert.Equal("L 3307 localhost:3306", Assert.Single(target.Tunnels).Summary);
        Assert.NotEqual(web.Extras.Tunnels[0].Id, target.Tunnels[0].Id);
    }

    [Fact]
    public void Plain_config_round_trip_and_key_paths_are_portable()
    {
        var doc = SshConfigDocument.Parse(Config);
        var text = HostExporter.ToConfig(doc.Blocks, Ssh);
        Assert.DoesNotContain("someone", text);
        Assert.Contains("IdentityFile ~/.ssh/id_web", text);
        Assert.Equal(["~/.ssh/id_web"], HostExporter.KeyFiles(doc.Blocks, Ssh));
        Assert.Equal(Config, doc.ToText()); // the open config is not touched
        Assert.Equal(2, HostImporter.Read(text).Entries.Count);
    }

    [Fact]
    public void Export_options_leave_things_out()
    {
        var blocks = SshConfigDocument.Parse(Config).Blocks;
        var e = HostImporter.Read(HostExporter.ToJson(blocks, State(), Ssh, new ExportOptions(Basics: false, Commands: false), DateTime.Now)).Entries[0].Extras;
        Assert.False(e.Favorite);
        Assert.Empty(e.Commands);
        Assert.Empty(e.Sites);
        Assert.Single(e.Tunnels);
    }

    [Theory]
    [InlineData("Host x\n  ProxyCommand calc.exe")]
    [InlineData("Host x\n  proxycommand=calc.exe")]
    [InlineData("Host x\n  \"ProxyCommand\" calc.exe")]
    [InlineData("Host x\n  LocalCommand calc.exe")]
    [InlineData("Host x\n  PermitLocalCommand yes")]
    [InlineData("Host x\n  KnownHostsCommand calc.exe")]
    [InlineData("Host x\n  PKCS11Provider evil.dll")]
    [InlineData("Host x\n  SecurityKeyProvider evil.dll")]
    [InlineData("Match exec \"calc.exe\"\n  User a")]
    [InlineData("Match host x EXEC calc.exe\n  User a")]
    [InlineData("Host x\n  \"Match\" exec calc.exe")]
    [InlineData("Host x\n  # hello\rProxyCommand calc.exe")]
    public void Lines_that_can_run_programs_are_flagged(string config) => Assert.NotEmpty(One(config).Risks);

    [Theory]
    [InlineData("Host x\n  HostName 203.0.113.5\n  ProxyJump bastion")]
    [InlineData("Host x\n  ProxyCommand none")]
    [InlineData("Host x\n  # ProxyCommand calc.exe")]
    [InlineData("Host x\n  PermitLocalCommand no")]
    public void Ordinary_hosts_are_not_flagged(string config) => Assert.Empty(One(config).Risks);

    [Fact]
    public void Includes_and_global_settings_are_left_out_with_a_note()
    {
        var file = HostImporter.Read("User root\nInclude other\n\nHost x\n  Include evil\n  User a\n");
        Assert.Equal(2, file.Notes.Count);
        Assert.Null(file.Entries[0].Block.Get("Include"));
        Assert.Equal("a", file.Entries[0].Block.Get("User"));
    }

    [Fact]
    public void Host_star_warns_that_it_affects_others()
    {
        var e = One("Host *\n  ForwardAgent yes\n  StrictHostKeyChecking no\n");
        Assert.True(e.AffectsOtherHosts);
        Assert.Equal(3, e.Notices.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("just some text")]
    [InlineData("{ not json")]
    [InlineData("{}")]
    [InlineData("{\"App\":\"Other\",\"Config\":\"Host x\"}")]
    [InlineData("{\"App\":\"SSH Manager\",\"Format\":99,\"Config\":\"Host x\"}")]
    [InlineData("{\"App\":\"SSH Manager\",\"Format\":\"x\"}")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----")]
    [InlineData("Host x\0")]
    public void Damaged_or_wrong_files_give_a_clear_error(string text) => Assert.Throws<FormatException>(() => HostImporter.Read(text));

    [Fact]
    public void Extras_from_a_file_are_made_safe()
    {
        var json = """
            {"App":"SSH Manager","Format":1,"Config":"Host x\n  User a\nHost y\n","Extras":{"X":{
              "DeviceType":"Toaster","StartFolder":"/tmp/$(reboot)",
              "Sites":[{"Name":null,"Folder":"/a","Owner":"-oProxyCommand=calc","Kinds":null,"Aliases":null},{"Folder":"/b\" & calc"},null],
              "Commands":[{"Command":"rm x","AskFirst":false,"Name":null,"Folder":null},{"Command":" "},null],
              "Tunnels":[{"LocalForwards":["-oProxyCommand=calc"],"RemoteForwards":null},null]},"y":null}}
            """;
        var file = HostImporter.Read(json);
        var e = file.Entries[0].Extras;
        Assert.Null(e.DeviceType);
        Assert.Null(e.StartFolder);
        Assert.Equal("", Assert.Single(e.Sites).Owner);
        Assert.True(Assert.Single(e.Commands).AskFirst);
        Assert.Empty(e.Tunnels);
        Assert.True(file.Entries[1].Extras.IsEmpty);
    }

    [Theory]
    [InlineData("web", true)]
    [InlineData("web www.example.com", true)]
    [InlineData("*.example.com !bad", true)]
    [InlineData("-oProxyCommand=calc", false)]
    [InlineData("web\"&calc", false)]
    [InlineData("a%PATH%", false)]
    [InlineData("  ", false)]
    public void Host_names_must_be_safe(string name, bool ok) => Assert.Equal(ok, HostImporter.NameProblem(name) is null);

    [Fact]
    public void Clashes_are_found_by_any_shared_name()
    {
        var mine = SshConfigDocument.Parse("Host a\n  User x\nHost web old\n  HostName 1.2.3.4\nMatch host z\n  User q\n").Blocks;

        Assert.Same(mine[1], HostImporter.FindExisting(Block("Host WEB"), mine));
        Assert.Null(HostImporter.FindExisting(Block("Host z"), mine));
        Assert.Same(mine[2], HostImporter.FindExisting(Block("Match host z"), mine));
        Assert.Equal(ImportStatus.New, HostImporter.Compare(Block("Host n"), null, Ssh));
        Assert.Equal(ImportStatus.Same, HostImporter.Compare(Block("Host a\n\tuser = x"), mine[0], Ssh));
        Assert.Equal(ImportStatus.NameTaken, HostImporter.Compare(Block("Host a\n  User y"), mine[0], Ssh));
    }

    [Theory]
    [InlineData("Host web\n  HostName 1.2.3.4\n  User a\n  IdentityFile ~/.ssh/other", true)]
    [InlineData("Host web\n  HostName 6.6.6.6\n  User a", false)]
    [InlineData("Host web\n  HostName 1.2.3.4\n  User a\n  Port 2222", false)]
    [InlineData("Host web\n  HostName 1.2.3.4\n  User a\n  ProxyJump evil", false)]
    public void A_saved_password_only_fits_the_same_login(string entry, bool same)
        => Assert.Equal(same, HostImporter.SameLoginTarget(Block(entry), Block("Host web\n  HostName 1.2.3.4\n  User a"), Ssh));

    [Fact]
    public void Imported_block_takes_the_files_line_endings()
    {
        var doc = SshConfigDocument.Parse("Host a\r\n    User x");
        doc.AddBlock(One("# group: G\nHost b\n    User y\n\n\n").Block);
        Assert.Equal("Host a\r\n    User x\r\n\r\n# group: G\r\nHost b\r\n    User y\r\n", doc.ToText());
    }

    [Fact]
    public void Merge_keeps_mine_skips_duplicates_and_can_be_undone()
    {
        var state = State();
        var before = HostExtras.Of(state, "web");
        var add = HostExtras.Of(State(), "web");
        Assert.False(add.AddsTo(state, "web"));
        add.Commands.Add(new SavedCommand { Name = "Pull", Command = "git pull" });
        Assert.True(add.AddsTo(state, "web"));

        add.MergeInto(state, "web");
        Assert.Equal(2, state.Commands["web"].Count);
        Assert.Single(state.Tunnels);

        before.Restore(state, "web");
        Assert.Equal("Status", Assert.Single(state.Commands["web"]).Name);
        Assert.True(state.IsFavorite("web"));
        new HostExtras().Restore(state, "web");
        Assert.True(HostExtras.Of(state, "web").IsEmpty);
        Assert.False(state.Commands.ContainsKey("web"));
    }

    [Theory]
    [InlineData("Host x\n  IdentityFile \\\\evil\\share\\key")]
    [InlineData("Host x\n  IdentityFile //evil/share/key")]
    [InlineData("Host x\n  UserKnownHostsFile ~/.ssh/known_hosts \"\\\\evil\\k\"")]
    public void Network_paths_are_flagged(string config) => Assert.NotEmpty(One(config).Risks);

    [Fact]
    public void Local_agent_pipe_is_fine() => Assert.Empty(One("Host x\n  IdentityAgent \\\\.\\pipe\\openssh-ssh-agent").Risks);

    // ---------- choosing and applying ----------

    private static string? Check(SshConfigDocument mine, Func<string, bool>? password, params ImportChoice[] choices)
        => ImportPlan.Validate(choices, (n, except) => mine.FindHost(n) is { } h && h != except, password ?? (_ => false), Ssh);

    [Fact]
    public void Choices_with_clashing_or_unsafe_names_are_refused()
    {
        var mine = SshConfigDocument.Parse("Host web\n  HostName 1.2.3.4\n");
        var web = One("Host web\n  HostName 6.6.6.6");
        Assert.NotNull(Check(mine, null));
        Assert.NotNull(Check(mine, null, new ImportChoice(web, ImportAction.Add, "web", null)));
        Assert.NotNull(Check(mine, null, new ImportChoice(web, ImportAction.Add, "-oX", null)));
        Assert.NotNull(Check(mine, null, new ImportChoice(web, ImportAction.Add, "a", null), new ImportChoice(web, ImportAction.Add, "A", null)));
        Assert.Null(Check(mine, null, new ImportChoice(web, ImportAction.Add, "web-2", null)));
        Assert.Null(Check(mine, null, new ImportChoice(web, ImportAction.Replace, "", mine.Blocks[0])));
    }

    [Fact]
    public void A_saved_password_is_never_pointed_at_another_server()
    {
        var mine = SshConfigDocument.Parse("Host web\n  HostName 1.2.3.4\n");
        Assert.NotNull(Check(mine, n => n == "web", new ImportChoice(One("Host web\n  HostName 6.6.6.6"), ImportAction.Replace, "", mine.Blocks[0])));
        Assert.Null(Check(mine, n => n == "web", new ImportChoice(One("Host web\n  HostName 1.2.3.4\n  Compression yes"), ImportAction.Replace, "", mine.Blocks[0])));
        Assert.NotNull(Check(mine, n => n == "old", new ImportChoice(One("Host old\n  HostName 6.6.6.6"), ImportAction.Add, "old", null)));
    }

    [Fact]
    public void Apply_adds_replaces_in_place_and_reports_what_was_there()
    {
        var doc = SshConfigDocument.Parse("Host web\n    HostName 1.2.3.4\n\nHost last\n    User z\n");
        var state = State();
        var add = new ImportChoice(One("Host web\n    User new"), ImportAction.Add, "web-2", null);
        add.Entry.Extras.StartFolder = "/srv";
        var replace = new ImportChoice(One("# group: G\nHost web\n    HostName 5.6.7.8\n"), ImportAction.Replace, "", doc.Blocks[0]);

        var (last, before) = ImportPlan.Apply([add, replace], doc, _ => doc, state, withExtras: true);

        Assert.Equal("# group: G\nHost web\n    HostName 5.6.7.8\n\nHost last\n    User z\n\nHost web-2\n    User new\n", doc.ToText());
        Assert.Same(doc.Blocks[0], last);
        Assert.Equal("/srv", state.StartFolders["web-2"]);
        Assert.Equal("/var/www/shop", state.StartFolders["web"]);
        Assert.True(before["web-2"].IsEmpty);
        Assert.False(before["web"].IsEmpty);
    }

    [Fact]
    public void Replacing_with_a_different_main_name_moves_the_extras()
    {
        var doc = SshConfigDocument.Parse("Host web\n    HostName 1.2.3.4\n");
        var state = State();
        var (_, before) = ImportPlan.Apply([new ImportChoice(One("Host shop web\n    HostName 1.2.3.4"), ImportAction.Replace, "", doc.Blocks[0])],
            doc, _ => doc, state, withExtras: true);
        Assert.True(HostExtras.Of(state, "web").IsEmpty);
        Assert.Equal("/var/www/shop", state.StartFolders["shop"]);
        Assert.Equal("shop", Assert.Single(state.Tunnels).Alias);

        foreach (var (alias, extras) in before) extras.Restore(state, alias);
        Assert.Equal("/var/www/shop", state.StartFolders["web"]);
        Assert.False(state.StartFolders.ContainsKey("shop"));
    }
}
