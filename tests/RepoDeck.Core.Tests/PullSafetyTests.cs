using RepoDeck.Core.Git;

namespace RepoDeck.Core.Tests;

/// <summary>The one rule behind Pull all and "repodeck-cli pull".</summary>
public sealed class PullSafetyTests
{
    private static RepoStatus Status(string? branch = "main", string? upstream = "origin/main", int? ahead = 0, int? behind = 0, int changed = 0) =>
        new(branch, upstream, ahead, behind, changed, 0);

    [Fact]
    public void Behind_and_clean_is_pulled()
    {
        var d = PullSafety.Evaluate(Status(behind: 3));
        Assert.Equal(PullDecisionKind.Pull, d.Kind);
        Assert.Null(d.Reason);
    }

    [Theory]
    [InlineData(1, "1 uncommitted change.")]
    [InlineData(4, "4 uncommitted changes.")]
    public void Uncommitted_changes_are_skipped(int changed, string reason)
    {
        var d = PullSafety.Evaluate(Status(behind: 1, changed: changed));
        Assert.Equal(PullDecisionKind.Skip, d.Kind);
        Assert.Equal(reason, d.Reason);
    }

    [Fact]
    public void Local_commits_are_skipped_even_when_diverged()
    {
        var ahead = PullSafety.Evaluate(Status(ahead: 2, behind: 1));
        Assert.Equal(PullDecisionKind.Skip, ahead.Kind);
        Assert.Equal("you have local commits too. Pull it on its own.", ahead.Reason);
    }

    [Fact]
    public void Dirty_wins_over_local_commits_as_in_the_window()
    {
        var d = PullSafety.Evaluate(Status(ahead: 1, behind: 1, changed: 2));
        Assert.Equal("2 uncommitted changes.", d.Reason);
    }

    [Fact]
    public void Up_to_date_has_nothing_to_pull_and_no_reason()
    {
        var d = PullSafety.Evaluate(Status());
        Assert.Equal(PullDecisionKind.NothingToPull, d.Kind);
        Assert.Null(d.Reason);
    }

    [Fact]
    public void Ahead_only_has_nothing_to_pull()
    {
        var d = PullSafety.Evaluate(Status(ahead: 2, behind: 0));
        Assert.Equal(PullDecisionKind.NothingToPull, d.Kind);
        Assert.Null(d.Reason);
    }

    [Fact]
    public void Dirty_but_not_behind_has_nothing_to_pull()
    {
        Assert.Equal(PullDecisionKind.NothingToPull, PullSafety.Evaluate(Status(changed: 5)).Kind);
    }

    [Theory]
    [InlineData(null, "origin/main", 0, 0)] // detached
    [InlineData("feature", null, null, null)] // not published
    [InlineData("main", "origin/main", null, null)] // remote branch gone
    public void No_upstream_to_compare_with_says_why_but_never_pulls(string? branch, string? upstream, int? ahead, int? behind)
    {
        var d = PullSafety.Evaluate(Status(branch, upstream, ahead, behind));
        Assert.Equal(PullDecisionKind.NothingToPull, d.Kind);
        Assert.Equal("not on a branch with an upstream.", d.Reason);
    }

    [Fact]
    public void Behind_without_a_usable_upstream_is_skipped()
    {
        var d = PullSafety.Evaluate(Status(branch: null, behind: 2));
        Assert.Equal(PullDecisionKind.Skip, d.Kind);
        Assert.Equal("not on a branch with an upstream.", d.Reason);
    }
}
