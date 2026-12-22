using RepoDeck.Core.Bulk;
using RepoDeck.Core.Git;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Tests for the high and medium bugs found in the third review (bugs 39, 41 and 43).</summary>
public sealed class ThirdReviewFixTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());

    public void Dispose() => _sandbox.Dispose();

    private static BranchOption Local(string name) => new(name, name, null, BranchKind.Local);

    private static string Env(string repo) => File.ReadAllText(Path.Combine(repo, ".env"));

    // Bug 39: a file Git ignores must never be replaced by the remote's or another branch's version.

    /// <summary>"me" has its own ignored .env; the remote has started tracking one.</summary>
    private string CloneWithIgnoredEnvInTheWay()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        CommitFile(upstream, ".gitignore", ".env\n", "Ignore .env");
        RunGit(upstream, "push");
        var me = _sandbox.Clone("me");
        WriteFile(me, ".env", "MY_SECRET=1");
        WriteFile(upstream, ".gitignore", string.Empty);
        CommitFile(upstream, ".env", "TEMPLATE=", "Track .env");
        RunGit(upstream, "push");
        return me;
    }

    [Fact]
    public async Task Pull_refuses_to_replace_an_ignored_file_and_names_it()
    {
        var me = CloneWithIgnoredEnvInTheWay();
        var before = Head(me);

        var pull = await _git.PullAsync(me);

        Assert.False(pull.Success);
        Assert.Contains(".env", pull.Summary);
        Assert.Contains("Nothing was changed", pull.Summary);
        Assert.Equal("MY_SECRET=1", Env(me));
        Assert.Equal(before, Head(me));
    }

    [Fact]
    public async Task Pull_all_and_the_command_line_leave_an_ignored_file_alone()
    {
        var me = CloneWithIgnoredEnvInTheWay();

        var outcome = Assert.Single(await new BulkRunner(_git).RunAsync(BulkCommand.Pull, [me], string.Empty));

        Assert.Equal(RepoAction.Failed, outcome.Action);
        Assert.Contains(".env", outcome.Message);
        Assert.Equal("MY_SECRET=1", Env(me));
    }

    [Fact]
    public async Task Pull_works_once_the_file_is_moved()
    {
        var me = CloneWithIgnoredEnvInTheWay();
        File.Move(Path.Combine(me, ".env"), Path.Combine(_sandbox.Root, "kept.env"));

        var pull = await _git.PullAsync(me);

        Assert.True(pull.Success, pull.Summary);
        Assert.Equal(_sandbox.RemoteHead(), Head(me));
    }

    [Theory]
    [InlineData(BranchKind.Local)]
    [InlineData(BranchKind.Remote)]
    public async Task Switching_refuses_to_replace_an_ignored_file(BranchKind kind)
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        RunGit(upstream, "switch", "-c", "other");
        CommitFile(upstream, ".env", "TEMPLATE=", "Track .env");
        RunGit(upstream, "push", "-u", "origin", "other");
        RunGit(upstream, "switch", "main");
        CommitFile(upstream, ".gitignore", ".env\n", "Ignore .env");
        RunGit(upstream, "push");
        var me = _sandbox.Clone("me");
        if (kind == BranchKind.Local)
        {
            RunGit(me, "branch", "other", "origin/other");
        }

        WriteFile(me, ".env", "MY_SECRET=1");
        var result = await _git.SwitchBranchAsync(me,
            kind == BranchKind.Local ? Local("other") : new BranchOption("origin/other", "other", "origin", BranchKind.Remote));

        Assert.False(result.Success);
        Assert.Contains(".env", result.Summary);
        Assert.Equal("MY_SECRET=1", Env(me));
        Assert.Equal("main", (await _git.GetStatusAsync(me)).Branch);
    }

    [Fact]
    public async Task The_first_pull_into_an_empty_clone_does_not_replace_an_ignored_file()
    {
        var empty = _sandbox.Clone("empty");
        File.AppendAllText(Path.Combine(empty, ".git", "info", "exclude"), "\n.env\n");
        WriteFile(empty, ".env", "MY_SECRET=1");
        var other = _sandbox.CloneWithFirstCommit("other");
        CommitFile(other, ".env", "TEMPLATE=", "Track .env");
        RunGit(other, "push");
        Assert.True((await _git.FetchAsync(empty)).Success);

        var pull = await _git.PullAsync(empty);

        Assert.False(pull.Success);
        Assert.Contains(".env", pull.Summary);
        Assert.Equal("MY_SECRET=1", Env(empty));
    }

    [Fact]
    public async Task Pulling_a_branch_that_was_just_deleted_on_the_remote_says_so()
    {
        var repo = _sandbox.CloneWithFirstCommit("one");
        RunGit(repo, "switch", "-c", "feature");
        CommitFile(repo, "f.txt", "f", "Feature");
        RunGit(repo, "push", "-u", "origin", "feature");
        RunGit(_sandbox.RemotePath, "branch", "-D", "feature");

        var pull = await _git.PullAsync(repo); // RepoDeck hasn't fetched since

        Assert.False(pull.Success);
        Assert.Contains("origin/feature no longer exists", pull.Summary);
    }

    // Bug 41: a submodule that moved on the remote is not a change of yours.

    private (string Upstream, string Me, string Library) CloneWithSubmodule()
    {
        var libraryRemote = Path.Combine(_sandbox.Root, "library.git");
        RunGit(_sandbox.Root, "init", "--bare", libraryRemote);
        var library = Path.Combine(_sandbox.Root, "library");
        RunGit(_sandbox.Root, "clone", libraryRemote, library);
        Configure(library);
        CommitFile(library, "lib.txt", "1", "Version 1");
        RunGit(library, "push", "-u", "origin", "HEAD");

        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        RunGit(upstream, "submodule", "add", libraryRemote, "libs/my lib");
        RunGit(upstream, "commit", "-m", "Add the library");
        RunGit(upstream, "push");
        var me = _sandbox.Clone("me");
        RunGit(me, "submodule", "update", "--init");
        Configure(Path.Combine(me, "libs/my lib"));
        return (upstream, me, library);
    }

    private static void MoveSubmoduleForward(string upstream, string library)
    {
        CommitFile(library, "lib.txt", "2", "Version 2");
        RunGit(library, "push");
        RunGit(Path.Combine(upstream, "libs/my lib"), "pull");
        RunGit(upstream, "commit", "-am", "Use version 2");
        RunGit(upstream, "push");
    }

    [Fact]
    public async Task Pull_moves_a_submodule_along_and_the_next_pull_all_still_works()
    {
        var (upstream, me, library) = CloneWithSubmodule();
        MoveSubmoduleForward(upstream, library);

        var first = Assert.Single(await new BulkRunner(_git).RunAsync(BulkCommand.Pull, [me], string.Empty));
        Assert.Equal(RepoAction.Pulled, first.Action);
        Assert.Equal(0, first.Changed);
        Assert.Null(first.Message);
        Assert.Equal("2", File.ReadAllText(Path.Combine(me, "libs/my lib/lib.txt")));

        CommitFile(upstream, "more.txt", "more", "More");
        RunGit(upstream, "push");
        var second = Assert.Single(await new BulkRunner(_git).RunAsync(BulkCommand.Pull, [me], string.Empty));
        Assert.Equal(RepoAction.Pulled, second.Action);
    }

    [Fact]
    public async Task Pull_leaves_a_submodule_alone_when_you_moved_it_yourself()
    {
        var (upstream, me, library) = CloneWithSubmodule();
        var submodule = Path.Combine(me, "libs/my lib");
        CommitFile(submodule, "mine.txt", "mine", "My own work");
        var mine = Head(submodule);
        CommitFile(upstream, "more.txt", "more", "More");
        RunGit(upstream, "push");

        var pull = await _git.PullAsync(me);

        Assert.True(pull.Success, pull.Summary);
        Assert.Equal(mine, Head(submodule));
    }

    [Fact]
    public async Task Pull_says_so_when_a_submodule_cannot_follow_and_keeps_your_file_in_it()
    {
        var (upstream, me, library) = CloneWithSubmodule();
        WriteFile(me, "libs/my lib/lib.txt", "my edit");
        MoveSubmoduleForward(upstream, library);

        var pull = await _git.PullAsync(me);

        Assert.True(pull.Success, pull.Summary);
        Assert.Contains("the submodule libs/my lib couldn't be updated", pull.Note);
        Assert.Equal("my edit", File.ReadAllText(Path.Combine(me, "libs/my lib/lib.txt")));
    }

    [Fact]
    public async Task A_submodule_that_is_not_checked_out_is_left_alone()
    {
        var (upstream, _, library) = CloneWithSubmodule();
        var bare = _sandbox.Clone("without-submodule");
        MoveSubmoduleForward(upstream, library);

        var pull = await _git.PullAsync(bare);

        Assert.True(pull.Success, pull.Summary);
        Assert.Null(pull.Note);
        Assert.Equal(_sandbox.RemoteHead(), Head(bare));
        Assert.Equal(0, (await _git.GetStatusAsync(bare)).ChangedFiles);
    }

    [Fact]
    public async Task Switching_branch_moves_the_submodule_too()
    {
        var (upstream, me, library) = CloneWithSubmodule();
        RunGit(me, "branch", "old");
        MoveSubmoduleForward(upstream, library);
        Assert.True((await _git.PullAsync(me)).Success);

        var result = await _git.SwitchBranchAsync(me, Local("old"));

        Assert.True(result.Success, result.Summary);
        Assert.Equal(0, (await _git.GetStatusAsync(me)).ChangedFiles);
        Assert.Equal("1", File.ReadAllText(Path.Combine(me, "libs/my lib/lib.txt")));
    }

    // Bug 43: "Publish again" recreates the branch where it was, not on origin.

    [Fact]
    public async Task Publish_again_goes_to_the_remote_and_name_the_branch_had()
    {
        var repo = _sandbox.CloneWithFirstCommit("one");
        var fork = Path.Combine(_sandbox.Root, "fork.git");
        RunGit(_sandbox.Root, "init", "--bare", fork);
        RunGit(repo, "remote", "add", "fork", fork);
        RunGit(repo, "switch", "-c", "feature");
        CommitFile(repo, "f.txt", "f", "Feature");
        RunGit(repo, "push", "-u", "fork", "feature:my-feature");
        RunGit(fork, "update-ref", "-d", "refs/heads/my-feature");
        Assert.True((await _git.FetchAsync(repo)).Success);
        Assert.True((await _git.GetStatusAsync(repo)).UpstreamGone);

        var push = await _git.PushAsync(repo, recreateGoneUpstream: true);

        Assert.True(push.Success, push.Summary);
        Assert.Equal(Head(repo), RunGit(fork, "rev-parse", "my-feature").Trim());
        Assert.Empty(RunGit(_sandbox.RemotePath, "branch", "--list", "*feature").Trim());
        var status = await _git.GetStatusAsync(repo);
        Assert.Equal("fork/my-feature", status.Upstream);
        Assert.Equal(0, status.Ahead);
    }
}
