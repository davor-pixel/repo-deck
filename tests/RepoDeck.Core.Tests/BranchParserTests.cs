using RepoDeck.Core.Git;

namespace RepoDeck.Core.Tests;

public class BranchParserTests
{
    [Fact]
    public void Lists_locals_first_then_remote_branches_that_have_no_local_copy()
    {
        var refs = new[]
        {
            "refs/heads/main",
            "refs/heads/Feature-b",
            "refs/remotes/origin/HEAD",
            "refs/remotes/origin/main",
            "refs/remotes/origin/feature-a",
            "refs/remotes/my/fork/topic",
        };

        var options = BranchParser.Parse(refs, ["origin", "my/fork"]);

        Assert.Equal(new[] { "Feature-b", "main", "my/fork/topic", "origin/feature-a" }, options.Select(o => o.DisplayName));
        var topic = options.Single(o => o.DisplayName == "my/fork/topic");
        Assert.Equal(BranchKind.Remote, topic.Kind);
        Assert.Equal("my/fork", topic.Remote);
        Assert.Equal("topic", topic.LocalName);
    }

    [Fact]
    public void Empty_input_gives_empty_list()
    {
        Assert.Empty(BranchParser.Parse([], []));
    }
}
