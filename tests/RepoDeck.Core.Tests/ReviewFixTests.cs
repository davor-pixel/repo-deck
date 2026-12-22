using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Tests for the bugs found in the review of 13 December 2026.</summary>
public sealed class ReviewFixTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public void Dispose() => _sandbox.Dispose();

    private string Projects => Path.Combine(_sandbox.Root, "projects");

    private string CloneIntoProjects(string name)
    {
        Directory.CreateDirectory(Projects);
        var path = Path.Combine(Projects, name);
        RunGit(Projects, "clone", _sandbox.RemotePath, path);
        Configure(path);
        return path;
    }

    private async Task<MainViewModel> StartAsync(bool autoFetch = false)
    {
        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = Projects, AutoFetch = autoFetch, ShowPush = true, ShowCommit = true }, null);
        await main.InitializeAsync();
        return main;
    }

    private void BreakRemote(string repo) =>
        RunGit(repo, "remote", "set-url", "origin", Path.Combine(_sandbox.Root, "no-such-remote.git"));

    /// <summary>Leaves <paramref name="repo"/> in the middle of a merge with one conflicted file.</summary>
    private void MakeConflict(string upstream, string repo)
    {
        CommitFile(upstream, "README.md", "theirs\n", "Theirs");
        RunGit(upstream, "push");
        CommitFile(repo, "README.md", "ours\n", "Ours");
        RunGit(repo, "fetch");
        Assert.Throws<InvalidOperationException>(() => RunGit(repo, "merge", "origin/main"));
    }

    [Fact]
    public async Task Commit_is_refused_while_a_merge_has_conflicts()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        MakeConflict(upstream, repo);
        var head = Head(repo);
        var main = await StartAsync();
        var row = Assert.Single(main.Repos);
        _prompts.CommitMessage = "Should never be used";

        await row.CommitCommand.ExecuteAsync();
        await row.CurrentOperation;

        Assert.Null(_prompts.LastCommitQuestion); // it never got as far as asking for a message
        Assert.True(row.IsError);
        Assert.Contains("merge conflict", row.Message);
        Assert.Equal(head, Head(repo));
        Assert.Equal(1, (await _git.GetStatusAsync(repo)).Conflicts);
    }

    [Fact]
    public async Task Commit_all_refuses_conflicts_even_when_called_directly()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        MakeConflict(upstream, repo);
        var head = Head(repo);

        var result = await _git.CommitAllAsync(repo, "Would commit conflict markers");

        Assert.False(result.Success);
        Assert.Contains("merge conflict", result.Summary);
        Assert.Equal(head, Head(repo));
        Assert.Equal(1, (await _git.GetStatusAsync(repo)).Conflicts);
    }

    [Fact]
    public async Task Pull_all_does_not_say_up_to_date_when_nothing_could_be_fetched()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        var main = await StartAsync();
        BreakRemote(repo);

        await main.PullAllCommand.ExecuteAsync();

        Assert.DoesNotContain("up to date", main.StatusText);
        Assert.StartsWith("Couldn't fetch any repository", main.StatusText);
        var row = Assert.Single(main.Repos);
        Assert.True(row.IsError);
        Assert.True(row.CouldNotFetch);
    }

    [Fact]
    public async Task Pull_all_counts_repositories_it_could_not_fetch()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var behind = CloneIntoProjects("a-behind");
        var broken = CloneIntoProjects("b-broken");
        var current = CloneIntoProjects("c-current");
        CommitFile(upstream, "new.txt", "n", "New upstream commit");
        RunGit(upstream, "push");
        RunGit(current, "pull");
        var main = await StartAsync();
        BreakRemote(broken);
        var brokenHead = Head(broken);

        await main.PullAllCommand.ExecuteAsync();

        Assert.StartsWith("Pulled 1, skipped 0, 1 couldn't be fetched (see the red rows)", main.StatusText);
        Assert.Equal(Head(upstream), Head(behind));
        Assert.Equal(brokenHead, Head(broken));

        // With only up-to-date and unreachable repositories left, it still doesn't claim all is well.
        await main.PullAllCommand.ExecuteAsync();
        Assert.StartsWith("Nothing to pull, but 1 couldn't be fetched", main.StatusText);
    }

    [Fact]
    public async Task A_failed_pull_stays_on_the_row_when_the_window_gets_focus_again()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        CommitFile(upstream, "new.txt", "n", "Upstream commit");
        RunGit(upstream, "push");
        CommitFile(repo, "mine.txt", "m", "Local commit");
        var main = await StartAsync();
        await main.FetchAllCommand.ExecuteAsync();
        var row = Assert.Single(main.Repos);
        await row.PullCommand.ExecuteAsync();
        Assert.True(row.IsError);
        var error = row.Message;
        WriteFile(repo, "edited-elsewhere.txt", "x");

        await Task.Delay(TimeSpan.FromSeconds(3.2)); // the focus refresh runs at most every 3 seconds
        await main.RefreshLocalAsync();

        Assert.Equal(error, row.Message);
        Assert.True(row.IsError);
        Assert.Equal(1, row.ChangedFiles); // the numbers are still refreshed

        // Pressing Refresh is a clean start.
        await main.RefreshCommand.ExecuteAsync();
        Assert.Equal(string.Empty, Assert.Single(main.Repos).Message);
    }

    [Fact]
    public async Task Background_fetch_keeps_results_and_clears_only_its_own_errors()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        CommitFile(upstream, "new.txt", "n", "Upstream commit");
        RunGit(upstream, "push");
        CommitFile(repo, "mine.txt", "m", "Local commit");
        var main = await StartAsync(autoFetch: true);
        var row = Assert.Single(main.Repos);

        await main.PullAllCommand.ExecuteAsync();
        Assert.Contains("local commits", row.Message);

        await main.AutoFetchTickAsync();
        Assert.Contains("local commits", row.Message); // the skip reason is still there

        // A fetch problem is added to it, and goes away again once fetching works.
        var goodUrl = RunGit(repo, "remote", "get-url", "origin").Trim();
        BreakRemote(repo);
        await main.AutoFetchTickAsync();
        Assert.True(row.CouldNotFetch);
        Assert.Contains("local commits", row.Message);

        RunGit(repo, "remote", "set-url", "origin", goodUrl);
        await main.AutoFetchTickAsync();
        Assert.False(row.IsError);
        Assert.StartsWith("Skipped by Pull all", row.Message);
        Assert.DoesNotContain("fetch", row.Message);
    }

    [Fact]
    public async Task A_missing_folder_message_goes_away_when_the_folder_is_back()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        var main = await StartAsync();
        var row = Assert.Single(main.Repos);
        var parked = repo + "-parked";
        Directory.Move(repo, parked);
        await row.RefreshAsync(keepResult: true);
        Assert.True(row.IsError);

        Directory.Move(parked, repo);
        await row.RefreshAsync(keepResult: true);

        Assert.False(row.IsError);
        Assert.Equal(string.Empty, row.Message);
    }

    private string PublishThenDeleteRemoteBranch(string repo)
    {
        RunGit(repo, "switch", "-c", "feature");
        CommitFile(repo, "f.txt", "f", "Feature");
        RunGit(repo, "push", "-u", "origin", "feature");
        RunGit(_sandbox.RemotePath, "branch", "-D", "feature");
        RunGit(repo, "fetch", "--prune");
        return RunGit(_sandbox.RemotePath, "branch", "--list", "feature").Trim();
    }

    private bool RemoteHasFeature() => RunGit(_sandbox.RemotePath, "branch", "--list", "feature").Trim().Length > 0;

    [Fact]
    public async Task Push_does_not_recreate_a_deleted_remote_branch_unless_told_to()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        Assert.Equal(string.Empty, PublishThenDeleteRemoteBranch(repo));
        Assert.True((await _git.GetStatusAsync(repo)).UpstreamGone);

        var refused = await _git.PushAsync(repo);
        Assert.False(refused.Success);
        Assert.Contains("no longer exists", refused.Summary);
        Assert.False(RemoteHasFeature());

        var pushed = await _git.PushAsync(repo, recreateGoneUpstream: true);
        Assert.True(pushed.Success, pushed.Summary);
        Assert.True(RemoteHasFeature());
    }

    [Fact]
    public async Task Push_button_asks_before_publishing_a_deleted_branch_again()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        PublishThenDeleteRemoteBranch(repo);
        var main = await StartAsync();
        var row = Assert.Single(main.Repos);

        _prompts.PublishAgainAnswer = false;
        await row.PushCommand.ExecuteAsync();
        await row.CurrentOperation;

        Assert.Equal(("one", "feature", "origin/feature"), _prompts.LastPublishAgainQuestion);
        Assert.False(RemoteHasFeature());

        _prompts.PublishAgainAnswer = true;
        await row.PushCommand.ExecuteAsync();
        await row.CurrentOperation;

        Assert.Equal("Pushed", row.Message);
        Assert.True(RemoteHasFeature());
    }

    [Fact]
    public async Task A_repository_inside_a_folder_called_worktrees_keeps_its_delete_warnings()
    {
        // The folder name alone must not make RepoDeck think this is a linked worktree,
        // because a linked worktree gets fewer warnings.
        _sandbox.CloneWithFirstCommit("upstream");
        var folder = Path.Combine(_sandbox.Root, "worktrees");
        Directory.CreateDirectory(folder);
        var repo = Path.Combine(folder, "one");
        RunGit(folder, "clone", _sandbox.RemotePath, repo);
        Configure(repo);
        CommitFile(repo, "mine.txt", "m", "Not pushed");
        RunGit(repo, "stash", "list");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        Assert.Contains(warnings, w => w.Contains("1 commit on local branches"));
        Assert.DoesNotContain(warnings, w => w.Contains("linked Git worktree"));
    }

    private sealed class FailingClone(Action<string, string> beforeFailing) : IGitRunner
    {
        private readonly GitRunner _real = new();

        public Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null)
        {
            if (args.Count > 0 && args[0] == "clone")
            {
                beforeFailing(workingDirectory, args[^1]);
                return Task.FromResult(new GitResult(128, string.Empty, "fatal: could not clone"));
            }

            return _real.RunAsync(workingDirectory, args, cancellationToken, timeout);
        }
    }

    [Fact]
    public async Task A_failed_clone_never_removes_a_folder_that_is_not_a_clone()
    {
        // Something else made a folder with that name after RepoDeck checked: it has no .git, so it stays.
        Directory.CreateDirectory(Projects);
        var runner = new FailingClone((parent, folder) =>
        {
            Directory.CreateDirectory(Path.Combine(parent, folder));
            File.WriteAllText(Path.Combine(parent, folder, "notes.txt"), "keep me");
        });

        var (result, path) = await new GitService(runner).CloneAsync("https://example.invalid/x.git", Projects, "fresh");

        Assert.False(result.Success);
        Assert.Contains("left alone", result.Summary);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(path, "notes.txt")));
    }

    [Fact]
    public async Task Pills_show_the_number_alone_because_the_window_adds_the_arrow()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        CommitFile(upstream, "new.txt", "n", "Upstream commit");
        RunGit(upstream, "push");
        CommitFile(repo, "mine.txt", "m", "Local commit");
        var main = await StartAsync();
        await main.FetchAllCommand.ExecuteAsync();
        var row = Assert.Single(main.Repos);

        Assert.Equal("1", row.BehindText);
        Assert.Equal("1", row.AheadText);
    }
}
