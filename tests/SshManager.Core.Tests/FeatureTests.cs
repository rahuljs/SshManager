using SshManager.Core.Config;
using SshManager.Core.Diff;
using SshManager.Core.State;
using SshManager.Core.Tunnels;

namespace SshManager.Core.Tests;

public class DiffTests
{
    [Fact]
    public void No_changes_gives_no_added_or_removed_lines()
    {
        var diff = TextDiff.Compute("a\nb\n", "a\nb\n");
        Assert.False(TextDiff.HasChanges(diff));
    }

    [Fact]
    public void Changed_line_shows_as_removed_then_added_with_context()
    {
        var oldText = string.Join("\n", Enumerable.Range(1, 20).Select(i => "line" + i)) + "\n";
        var newText = oldText.Replace("line10\n", "line10 changed\n");
        var diff = TextDiff.Compute(oldText, newText, context: 2);

        Assert.Contains(diff, d => d.Kind == DiffKind.Removed && d.Text == "line10");
        Assert.Contains(diff, d => d.Kind == DiffKind.Added && d.Text == "line10 changed");
        Assert.Equal(2, diff.Count(d => d.Kind == DiffKind.Gap)); // lines 1-7 and 13-20 collapsed
        Assert.DoesNotContain(diff, d => d.Text == "line1");
    }

    [Fact]
    public void Line_ending_style_alone_is_not_a_change()
    {
        Assert.False(TextDiff.HasChanges(TextDiff.Compute("a\r\nb\r\n", "a\nb\n")));
    }
}

public class ValidatorTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("22", null)]
    [InlineData("65535", null)]
    [InlineData("0", "Port must be a number from 1 to 65535.")]
    [InlineData("abc", "Port must be a number from 1 to 65535.")]
    public void Port(string? value, string? error) => Assert.Equal(error, HostValidator.ValidatePort(value));

    [Fact]
    public void Alias_taken_by_another_host_is_an_error()
    {
        Assert.NotNull(HostValidator.ValidatePatterns("web prod", a => a == "prod"));
        Assert.Null(HostValidator.ValidatePatterns("web", a => a == "prod"));
        Assert.NotNull(HostValidator.ValidatePatterns("  ", _ => false));
    }

    [Fact]
    public void ProxyJump_warns_only_for_unknown_bare_names()
    {
        Assert.Null(HostValidator.ProxyJumpWarning("bastion", a => a == "bastion"));
        Assert.Null(HostValidator.ProxyJumpWarning("user@1.2.3.4:2222", _ => false));
        Assert.Null(HostValidator.ProxyJumpWarning("jump.example.com", _ => false));
        Assert.NotNull(HostValidator.ProxyJumpWarning("bastoin", a => a == "bastion"));
    }

    [Fact]
    public void Tilde_ssh_paths_map_to_the_configured_ssh_directory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sshm-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(Path.Combine(dir, "id_ed25519"), HostValidator.ExpandPath("~/.ssh/id_ed25519", dir));
    }
}

public class StateTests
{
    [Fact]
    public void Rename_carries_favourite_recent_and_test_result()
    {
        var state = new AppState();
        state.ToggleFavorite("old");
        state.AddRecent("old");
        state.LastTests["old"] = new TestRecord(true, DateTime.Now, "");

        state.RenameAlias("old", "new");

        Assert.True(state.IsFavorite("new"));
        Assert.Equal("new", state.Recent[0].Alias);
        Assert.True(state.LastTests.ContainsKey("NEW"));
    }

    [Fact]
    public void State_round_trips_through_json_and_survives_corruption()
    {
        var path = Path.Combine(Path.GetTempPath(), "sshm-" + Guid.NewGuid().ToString("N"), "state.json");
        var store = new AppStateStore(path);
        var state = new AppState();
        state.ToggleFavorite("roots");
        state.LastTests["roots"] = new TestRecord(false, DateTime.Now, "Permission denied");
        store.Save(state);

        var loaded = store.Load();
        Assert.True(loaded.IsFavorite("roots"));
        Assert.True(loaded.LastTests.ContainsKey("ROOTS"));

        File.WriteAllText(path, "{ not json");
        Assert.Empty(store.Load().Favorites);
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }
}

public class IncludeTests
{
    [Fact]
    public void Includes_resolve_relative_globs_sorted_and_nested()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sshm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "config.d"));
        File.WriteAllText(Path.Combine(dir, "config.d", "b.conf"), "Host b\n");
        File.WriteAllText(Path.Combine(dir, "config.d", "a.conf"), "Include extra\nHost a\n");
        File.WriteAllText(Path.Combine(dir, "extra"), "Host x\n");
        var main = Path.Combine(dir, "config");
        var doc = SshConfigDocument.Parse("Include config.d/*.conf\nInclude missing %d/nope\n");

        var files = IncludeResolver.Resolve(doc, dir, main).Select(Path.GetFileName).ToList();

        Assert.Equal(["a.conf", "extra", "b.conf"], files);
        Directory.Delete(dir, true);
    }
}

public class TunnelTests
{
    [Fact]
    public void Args_convert_config_style_forwards_and_end_with_alias()
    {
        var spec = new TunnelSpec { Alias = "roots", LocalForwards = ["3307 localhost:3306"], DynamicForwards = ["1080"] };
        var args = spec.BuildArgs(null);

        Assert.Equal("-N", args[0]);
        Assert.Contains("ExitOnForwardFailure=yes", args);
        Assert.Contains("BatchMode=yes", args);
        int l = args.ToList().IndexOf("-L");
        Assert.Equal("3307:localhost:3306", args[l + 1]);
        Assert.Equal("roots", args[^1]);
        Assert.DoesNotContain("-F", args);
    }
}
