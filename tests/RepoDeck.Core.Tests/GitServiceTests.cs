using RepoDeck.Core.Git;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Runs RepoDeck's git operations against real temporary repositories.</summary>
public sealed class GitServiceTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public async Task Fetch_shows_behind_count_and_pull_fast_forwards()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var b = _sandbox.Clone("b");
        CommitFile(a, "one.txt", "1", "One");
        CommitFile(a, "two.txt", "2", "Two");
        RunGit(a, "push");

        Assert.Equal(0, (await _git.GetStatusAsync(b)).Behind);
        Assert.True((await _git.FetchAsync(b)).Success);
        var before = await _git.GetStatusAsync(b);
        Assert.Equal(2, before.Behind);
        Assert.Equal(0, before.Ahead);

        var pull = await _git.PullAsync(b);

        Assert.True(pull.Success, pull.Summary);
        Assert.Equal(0, (await _git.GetStatusAsync(b)).Behind);
        Assert.Equal(Head(a), Head(b));
    }

    [Fact]
    public async Task Pull_refuses_when_histories_diverged_and_changes_nothing()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var b = _sandbox.Clone("b");
        CommitFile(a, "a.txt", "a", "From A");
        RunGit(a, "push");
        CommitFile(b, "b.txt", "b", "From B");
        var headBefore = Head(b);
        await _git.FetchAsync(b);

        var pull = await _git.PullAsync(b);

        Assert.False(pull.Success);
        Assert.Contains("fast-forward", pull.Summary);
        Assert.Equal(headBefore, Head(b));
        Assert.True(File.Exists(Path.Combine(b, "b.txt")));
    }

    [Fact]
    public async Task Pull_with_rebase_configured_still_only_fast_forwards()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var b = _sandbox.Clone("b");
        RunGit(b, "config", "pull.rebase", "true");
        CommitFile(a, "a.txt", "a", "From A");
        RunGit(a, "push");
        CommitFile(b, "b.txt", "b", "From B");
        var headBefore = Head(b);

        var pull = await _git.PullAsync(b);

        Assert.False(pull.Success);
        Assert.Equal(headBefore, Head(b));
    }

    [Fact]
    public async Task Push_sends_local_commits()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        CommitFile(a, "x.txt", "x", "X");
        Assert.Equal(1, (await _git.GetStatusAsync(a)).Ahead);

        var push = await _git.PushAsync(a);

        Assert.True(push.Success, push.Summary);
        Assert.Equal(Head(a), _sandbox.RemoteHead());
        Assert.Equal(0, (await _git.GetStatusAsync(a)).Ahead);
    }

    [Fact]
    public async Task Push_is_rejected_when_remote_has_new_commits_and_never_forces()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var b = _sandbox.Clone("b");
        CommitFile(a, "a.txt", "a", "From A");
        RunGit(a, "push");
        var remoteBefore = _sandbox.RemoteHead();
        CommitFile(b, "b.txt", "b", "From B");

        var push = await _git.PushAsync(b);

        Assert.False(push.Success);
        Assert.Equal("The remote has new commits that you don't have yet. Pull first, then push. Nothing was pushed.", push.Summary);
        Assert.Equal(remoteBefore, _sandbox.RemoteHead());
    }

    [Fact]
    public async Task Push_publishes_a_new_branch_and_sets_its_upstream()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "-c", "feature");
        CommitFile(a, "f.txt", "f", "Feature");
        Assert.False((await _git.GetStatusAsync(a)).HasUpstream);

        var push = await _git.PushAsync(a);

        Assert.True(push.Success, push.Summary);
        var status = await _git.GetStatusAsync(a);
        Assert.Equal("origin/feature", status.Upstream);
        Assert.Equal(Head(a), _sandbox.RemoteHead("feature"));
    }

    [Fact]
    public async Task Push_without_remote_explains_why()
    {
        var path = Path.Combine(_sandbox.Root, "local-only");
        RunGit(_sandbox.Root, "init", "-b", "main", path);
        Configure(path);
        CommitFile(path, "a.txt", "a", "A");

        var push = await _git.PushAsync(path);

        Assert.False(push.Success);
        Assert.Contains("no remote", push.Summary);
    }

    [Fact]
    public async Task Commit_all_stages_new_changed_and_deleted_files()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        CommitFile(a, "delete-me.txt", "bye", "Add file to delete");
        WriteFile(a, "README.md", "changed\n");
        WriteFile(a, "sub/new.txt", "new\n");
        File.Delete(Path.Combine(a, "delete-me.txt"));
        Assert.Equal(3, (await _git.GetStatusAsync(a)).ChangedFiles);

        var commit = await _git.CommitAllAsync(a, "  Update things  ");

        Assert.True(commit.Success, commit.Summary);
        var status = await _git.GetStatusAsync(a);
        Assert.Equal(0, status.ChangedFiles);
        Assert.Equal(2, status.Ahead);
        Assert.Equal("Update things", RunGit(a, "log", "-1", "--format=%s").Trim());
    }

    [Fact]
    public async Task Commit_needs_a_message()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "new.txt", "x");
        var headBefore = Head(a);

        var commit = await _git.CommitAllAsync(a, "   ");

        Assert.False(commit.Success);
        Assert.Equal(headBefore, Head(a));
        Assert.Equal(1, (await _git.GetStatusAsync(a)).ChangedFiles);
    }

    [Fact]
    public async Task Commit_with_nothing_changed_fails_cleanly()
    {
        var a = _sandbox.CloneWithFirstCommit("a");

        var commit = await _git.CommitAllAsync(a, "Nothing");

        Assert.False(commit.Success);
        Assert.Contains("nothing to commit", commit.Summary);
    }

    [Fact]
    public async Task Branch_list_and_switching_to_local_and_remote_branches()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "-c", "feature");
        CommitFile(a, "f.txt", "f", "Feature");
        RunGit(a, "push", "-u", "origin", "feature");
        RunGit(a, "switch", "-c", "local-only", "main");
        var b = _sandbox.Clone("b");

        var branchesB = await _git.GetBranchesAsync(b);
        Assert.Equal(new[] { "main", "origin/feature" }, branchesB.Select(o => o.DisplayName));

        var switchRemote = await _git.SwitchBranchAsync(b, branchesB.Single(o => o.DisplayName == "origin/feature"));
        Assert.True(switchRemote.Success, switchRemote.Summary);
        var status = await _git.GetStatusAsync(b);
        Assert.Equal("feature", status.Branch);
        Assert.Equal("origin/feature", status.Upstream);

        var branchesA = await _git.GetBranchesAsync(a);
        var switchLocal = await _git.SwitchBranchAsync(a, branchesA.Single(o => o.DisplayName == "main"));
        Assert.True(switchLocal.Success, switchLocal.Summary);
        Assert.Equal("main", (await _git.GetStatusAsync(a)).Branch);
    }

    [Fact]
    public async Task Switching_is_refused_when_it_would_overwrite_local_changes()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "-c", "other");
        CommitFile(a, "README.md", "other version\n", "Change on other");
        RunGit(a, "switch", "main");
        WriteFile(a, "README.md", "my unsaved work\n");

        var result = await _git.SwitchBranchAsync(a, new BranchOption("other", "other", null, BranchKind.Local));

        Assert.False(result.Success);
        Assert.Equal("main", (await _git.GetStatusAsync(a)).Branch);
        Assert.Equal("my unsaved work\n", File.ReadAllText(Path.Combine(a, "README.md")));
    }

    [Fact]
    public async Task Detached_head_is_reported_and_push_is_refused()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "--detach", "HEAD");

        Assert.True((await _git.GetStatusAsync(a)).IsDetached);
        Assert.False((await _git.PushAsync(a)).Success);
        Assert.False((await _git.PullAsync(a)).Success);
    }

    [Fact]
    public async Task Status_of_a_folder_that_is_not_a_repository_throws_a_readable_error()
    {
        var plain = Path.Combine(_sandbox.Root, "plain");
        Directory.CreateDirectory(plain);
        // Stop git from looking for a repository in the folders above the sandbox.
        var runner = new GitRunner(environment: new Dictionary<string, string> { ["GIT_CEILING_DIRECTORIES"] = _sandbox.Root });
        var ex = await Assert.ThrowsAsync<GitException>(() => new GitService(runner).GetStatusAsync(plain));
        Assert.Contains("not a git repository", ex.Message);
    }

    [Fact]
    public async Task Missing_git_executable_gives_a_readable_message()
    {
        var git = new GitService(new GitRunner("git-does-not-exist-here"));

        var result = await git.FetchAsync(_sandbox.Root);

        Assert.False(result.Success);
        Assert.Contains("Install Git for Windows", result.Summary);
    }
}
