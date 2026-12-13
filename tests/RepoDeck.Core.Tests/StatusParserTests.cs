using RepoDeck.Core.Git;

namespace RepoDeck.Core.Tests;

public class StatusParserTests
{
    [Fact]
    public void Reads_branch_upstream_ahead_behind_and_counts_every_kind_of_change()
    {
        const string output =
            "# branch.oid 1234567890abcdef1234567890abcdef12345678\n" +
            "# branch.head main\n" +
            "# branch.upstream origin/main\n" +
            "# branch.ab +2 -5\n" +
            "1 .M N... 100644 100644 100644 aaa bbb src/Program.cs\n" +
            "1 A. N... 000000 100644 100644 000 ccc src/New.cs\n" +
            "2 R. N... 100644 100644 100644 ddd eee R100 src/Renamed.cs\tsrc/Old.cs\n" +
            "u UU N... 100644 100644 100644 100644 f1 f2 f3 src/Conflict.cs\n" +
            "? notes.txt\n" +
            "! bin/ignored.dll\n";

        var status = StatusParser.Parse(output);

        Assert.Equal("main", status.Branch);
        Assert.Equal("origin/main", status.Upstream);
        Assert.Equal(2, status.Ahead);
        Assert.Equal(5, status.Behind);
        Assert.Equal(5, status.ChangedFiles);
        Assert.Equal(1, status.Conflicts);
        Assert.False(status.IsDetached);
        Assert.False(status.UpstreamGone);
    }

    [Fact]
    public void Detached_head_has_no_branch()
    {
        var status = StatusParser.Parse("# branch.oid abc\n# branch.head (detached)\n");

        Assert.True(status.IsDetached);
        Assert.Null(status.Branch);
        Assert.False(status.HasUpstream);
    }

    [Fact]
    public void Branch_without_upstream_has_unknown_ahead_and_behind()
    {
        var status = StatusParser.Parse("# branch.oid abc\r\n# branch.head feature/login\r\n? a.txt\r\n");

        Assert.Equal("feature/login", status.Branch);
        Assert.False(status.HasUpstream);
        Assert.Null(status.Ahead);
        Assert.Null(status.Behind);
        Assert.Equal(1, status.ChangedFiles);
    }

    [Fact]
    public void Upstream_without_counts_means_the_remote_branch_is_gone()
    {
        var status = StatusParser.Parse("# branch.oid abc\n# branch.head old\n# branch.upstream origin/old\n");

        Assert.True(status.UpstreamGone);
    }

    [Fact]
    public void Clean_repository_counts_zero()
    {
        var status = StatusParser.Parse("# branch.oid abc\n# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -0\n");

        Assert.Equal(0, status.ChangedFiles);
        Assert.Equal(0, status.Ahead);
        Assert.Equal(0, status.Behind);
    }
}
