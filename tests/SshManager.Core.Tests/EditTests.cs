using SshManager.Core.Config;

namespace SshManager.Core.Tests;

public class EditTests
{
    private const string Sample =
        "# my config\n" +
        "ServerAliveInterval 60\n" +
        "\n" +
        "# group: Roots\n" +
        "Host roots\n" +
        "\tHostName 10.0.0.1\n" +
        "\tUser deploy\n" +
        "\n" +
        "Host vwa\n" +
        "    HostName = 10.0.0.2\n" +
        "    IdentityFile ~/.ssh/a\n" +
        "    IdentityFile ~/.ssh/b\n" +
        "\n" +
        "Host *\n" +
        "    AddKeysToAgent yes\n";

    private static SshConfigDocument Doc() => SshConfigDocument.Parse(Sample);

    [Fact]
    public void Changing_a_value_keeps_indent_and_separator_and_nothing_else_changes()
    {
        var doc = Doc();
        doc.FindHost("vwa")!.Set("HostName", "10.9.9.9", doc.NewLine);
        Assert.Equal(Sample.Replace("HostName = 10.0.0.2", "HostName = 10.9.9.9"), doc.ToText());
    }

    [Fact]
    public void New_option_is_inserted_after_last_directive_with_block_indent()
    {
        var doc = Doc();
        doc.FindHost("roots")!.Set("Port", "2222", doc.NewLine);
        Assert.Equal(Sample.Replace("\tUser deploy\n", "\tUser deploy\n\tPort 2222\n"), doc.ToText());
    }

    [Fact]
    public void Blank_value_removes_the_option()
    {
        var doc = Doc();
        doc.FindHost("roots")!.Set("User", "  ", doc.NewLine);
        Assert.Equal(Sample.Replace("\tUser deploy\n", ""), doc.ToText());
    }

    [Fact]
    public void Set_only_touches_first_of_repeated_keywords()
    {
        var doc = Doc();
        var vwa = doc.FindHost("vwa")!;
        vwa.Set("IdentityFile", "~/.ssh/c", doc.NewLine);
        Assert.Equal(["~/.ssh/c", "~/.ssh/b"], vwa.GetAll("IdentityFile"));
    }

    [Fact]
    public void Rename_changes_only_the_host_line()
    {
        var doc = Doc();
        doc.FindHost("roots")!.SetPatterns("roots-prod");
        Assert.Equal(Sample.Replace("Host roots\n", "Host roots-prod\n"), doc.ToText());
    }

    [Fact]
    public void Delete_removes_block_and_its_group_comment()
    {
        var doc = Doc();
        doc.Remove(doc.FindHost("roots")!);
        var expected = Sample.Replace("# group: Roots\nHost roots\n\tHostName 10.0.0.1\n\tUser deploy\n\n", "");
        Assert.Equal(expected, doc.ToText());
    }

    [Fact]
    public void AddHost_appends_after_a_blank_line_with_group()
    {
        var doc = Doc();
        var block = doc.AddHost("new", "Work");
        block.Set("HostName", "example.com", doc.NewLine);
        Assert.Equal(Sample + "\n# group: Work\nHost new\n    HostName example.com\n", doc.ToText());
    }

    [Fact]
    public void AddHost_to_file_without_trailing_newline()
    {
        var doc = SshConfigDocument.Parse("Host a\n    HostName x");
        doc.AddHost("b").Set("User", "u", doc.NewLine);
        Assert.Equal("Host a\n    HostName x\n\nHost b\n    User u\n", doc.ToText());
    }

    [Fact]
    public void AddHost_to_empty_file()
    {
        var doc = SshConfigDocument.Parse("");
        doc.AddHost("a").Set("HostName", "x", doc.NewLine);
        Assert.Equal($"Host a{Environment.NewLine}    HostName x{Environment.NewLine}", doc.ToText()); // a new file gets the system's own line ends
    }

    [Fact]
    public void Duplicate_inserts_renamed_copy_after_source()
    {
        var doc = Doc();
        var copy = doc.Duplicate(doc.FindHost("roots")!, "roots-copy");
        Assert.Equal(1, doc.Blocks.IndexOf(copy));
        Assert.Equal("Roots", copy.Group);
        Assert.Equal("10.0.0.1", copy.Get("HostName"));
        Assert.Equal("10.0.0.1", doc.FindHost("roots")!.Get("HostName"));
        Assert.Contains("\nHost roots-copy\n\tHostName 10.0.0.1\n", doc.ToText());
    }

    [Fact]
    public void Group_can_be_set_changed_and_cleared()
    {
        var doc = Doc();
        var vwa = doc.FindHost("vwa")!;
        vwa.SetGroup("Schools", doc.NewLine);
        Assert.Equal("Schools", vwa.Group);
        vwa.SetGroup("Work", doc.NewLine);
        Assert.Equal("Work", vwa.Group);
        vwa.SetGroup(null, doc.NewLine);
        Assert.Equal(Sample, doc.ToText());
    }

    [Fact]
    public void ReplaceBlock_swaps_raw_text_in_place()
    {
        var doc = Doc();
        var roots = doc.FindHost("roots")!;
        var text = doc.BlockToText(roots).Replace("User deploy", "User admin");
        doc.ReplaceBlock(roots, text);
        Assert.Equal(Sample.Replace("User deploy", "User admin"), doc.ToText());
    }

    [Fact]
    public void ReplaceBlock_rejects_two_hosts()
    {
        var doc = Doc();
        Assert.Throws<FormatException>(() => doc.ReplaceBlock(doc.Blocks[0], "Host a\nHost b\n"));
    }
}
