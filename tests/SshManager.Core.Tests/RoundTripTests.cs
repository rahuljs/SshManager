using System.Text;
using SshManager.Core.Config;

namespace SshManager.Core.Tests;

public class RoundTripTests
{
    public static TheoryData<string> Samples => new()
    {
        "",
        "Host a\n    HostName 1.2.3.4\n",
        "Host a\r\n    HostName 1.2.3.4\r\n    User root\r\n",
        "Host a\n  HostName 1.2.3.4",                                   // no trailing newline
        "﻿Host a\n\tHostName x\n",                                 // BOM + tabs
        "Host a\n    HostName=1.2.3.4\n    Port = 2222\n",               // '=' separators
        "# global\nInclude config.d/*\nServerAliveInterval 60\n\nHost *\n    AddKeysToAgent yes\n",
        "Host a\n    HostName x\n\n# Production\n# group: Work\nHost prod web\n    User deploy   \n\n\n",
        "Match host *.internal exec \"true\"\n    User admin\n\nHost b\n    HostName y\n",
        "Host a\r\n    HostName x\n    User y\r\n",                      // mixed endings
        "   \n\t\n# only comments\n",
        "Host a\n    # indented comment stays in the block\n    HostName x\n#column0 trailing\n",
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Parse_then_ToText_is_identical(string text)
    {
        Assert.Equal(text, SshConfigDocument.Parse(text).ToText());
    }

    [Fact]
    public void Real_user_config_round_trips_byte_for_byte()
    {
        var path = Environment.GetEnvironmentVariable("SSHMANAGER_TEST_CONFIG") ?? ConfigFileService.DefaultPath;
        if (!File.Exists(path)) return; // nothing to check on this machine

        var bytes = File.ReadAllBytes(path);
        var doc = SshConfigDocument.Parse(Encoding.UTF8.GetString(bytes));
        Assert.Equal(bytes, new UTF8Encoding(false).GetBytes(doc.ToText()));
    }

    [Fact]
    public void Leading_column0_comments_belong_to_the_next_host()
    {
        var doc = SshConfigDocument.Parse("Host a\n    HostName x\n\n# Production box\n# group: Work\nHost prod\n    HostName y\n");
        Assert.Equal(2, doc.Blocks.Count);
        Assert.Equal(2, doc.Blocks[1].LeadingComments.Count);
        Assert.Equal("Work", doc.Blocks[1].Group);
        Assert.Null(doc.Blocks[0].Group);
    }

    [Fact]
    public void Match_blocks_and_includes_are_recognised()
    {
        var doc = SshConfigDocument.Parse("Include ~/.ssh/extra\nMatch host x\n    User y\nHost *\n    Port 22\n");
        Assert.True(doc.Blocks[0].IsMatch);
        Assert.True(doc.Blocks[1].IsWildcard);
        Assert.Equal(["~/.ssh/extra"], doc.Includes);
    }
}
