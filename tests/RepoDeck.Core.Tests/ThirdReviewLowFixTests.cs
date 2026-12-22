using System.Diagnostics;
using RepoDeck.Core.Bulk;
using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Tests for the low bugs fixed after the third review (bugs 27, 29 to 33, 35, 44 to 47 and 49).</summary>
public sealed class ThirdReviewLowFixTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public void Dispose() => _sandbox.Dispose();

    /// <summary>The real git, with a chance to do something else first for a command.</summary>
    private sealed class HookedRunner : IGitRunner
    {
        private readonly GitRunner _real = new();

        /// <summary>Gets the folder and the command. Return a result to use it instead of running git.</summary>
        public Func<string, string, Task<GitResult?>> Before { get; set; } = (_, _) => Task.FromResult<GitResult?>(null);

        public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null) =>
            await Before(workingDirectory, args[0]) ?? await _real.RunAsync(workingDirectory, args, cancellationToken, timeout);
    }

    private async Task<(MainViewModel Main, string[] Paths, string Upstream)> StartAsync(IGitRunner runner, int count)
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var paths = Enumerable.Range(0, count).Select(i => _sandbox.Clone($"repo{(char)('a' + i)}")).ToArray();
        var settings = new AppSettings { RootFolder = _sandbox.Root, AutoFetch = false, Repositories = [.. paths] };
        var main = new MainViewModel(new GitService(runner), _prompts, settings, null);
        await main.InitializeAsync();
        return (main, paths, upstream);
    }

    // Bug 27

    [Fact]
    public async Task The_delete_warning_lists_ignored_files_even_when_git_hides_untracked_ones()
    {
        var repo = _sandbox.CloneWithFirstCommit("one");
        CommitFile(repo, ".gitignore", ".env\n", "Ignore .env");
        RunGit(repo, "push");
        RunGit(repo, "config", "status.showUntrackedFiles", "no");
        WriteFile(repo, ".env", "SECRET=1");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        Assert.Contains(warnings, w => w.Contains(".env"));
    }

    // Bug 29

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "Name": "Photos", "Repositories": null }""")]
    [InlineData("""{ "Name": null, "Repositories": null }""")]
    public void An_empty_group_next_to_the_old_RepoGroups_does_not_stop_the_start(string group)
    {
        var file = Path.Combine(_sandbox.Root, "settings.json");
        File.WriteAllText(file, $$"""{ "CustomGroups": [ {{group}} ], "RepoGroups": { "C:\\Work\\a": "Photos" } }""");

        var settings = AppSettings.Load(file);

        var photos = Assert.Single(settings.CustomGroups!);
        Assert.Equal("Photos", photos.Name);
        Assert.Equal([@"C:\Work\a"], photos.Repositories);
    }

    // Bug 30

    [Fact]
    public async Task A_background_fetch_problem_keeps_the_pull_error_and_gives_it_back()
    {
        var offline = false;
        var runner = new HookedRunner
        {
            Before = (_, command) => Task.FromResult(offline && command == "fetch" ? new GitResult(1, "", "fatal: offline") : null),
        };
        var (main, _, _) = await StartAsync(runner, 1);
        var row = main.Repos[0];
        RunGit(row.Path, "switch", "-c", "local-only");
        await row.RefreshAsync();
        await row.PullCommand.ExecuteAsync();
        var pullError = row.Message;
        Assert.True(row.IsError);
        Assert.False(row.CouldNotFetch);

        offline = true;
        await row.FetchAsync(keepResult: true);
        await row.FetchAsync(keepResult: true); // twice: the problem is added once
        Assert.StartsWith(pullError.TrimEnd('.'), row.Message);
        Assert.EndsWith("The latest fetch failed too: fatal: offline", row.Message);
        Assert.Equal(2, row.Message.Split("fatal: offline").Length);
        Assert.True(row.CouldNotFetch);

        offline = false;
        await row.FetchAsync(keepResult: true);
        Assert.Equal(pullError, row.Message);
        Assert.True(row.IsError);
        Assert.False(row.CouldNotFetch);
    }

    [Fact]
    public async Task A_skip_reason_turns_black_again_after_a_background_fetch_problem()
    {
        var offline = false;
        var runner = new HookedRunner
        {
            Before = (_, command) => Task.FromResult(offline && command == "fetch" ? new GitResult(1, "", "fatal: offline") : null),
        };
        var (main, paths, upstream) = await StartAsync(runner, 1);
        CommitFile(upstream, "new.txt", "new", "New");
        RunGit(upstream, "push");
        WriteFile(paths[0], "mine.txt", "mine");
        await main.PullAllAsync();
        var reason = main.Repos[0].Message;
        Assert.Contains("Skipped by Pull all", reason);

        offline = true;
        await main.Repos[0].FetchAsync(keepResult: true);
        Assert.True(main.Repos[0].IsError);
        offline = false;
        await main.Repos[0].FetchAsync(keepResult: true);

        Assert.Equal(reason, main.Repos[0].Message);
        Assert.False(main.Repos[0].IsError);
    }

    // Bug 31

    [Fact]
    public async Task Fetching_does_not_stay_on_screen_after_a_window_is_cancelled()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new HookedRunner();
        var (main, _, _) = await StartAsync(runner, 1);
        runner.Before = async (_, command) =>
        {
            if (command == "fetch")
            {
                await gate.Task;
            }

            return null;
        };
        var fetch = main.FetchAllAsync();
        Assert.StartsWith("Fetching", main.StatusText);
        _prompts.WhilePickingFolder = () =>
        {
            gate.SetResult();
            Assert.True(fetch.Wait(TimeSpan.FromSeconds(20))); // the fetch ends while the window is open
        };
        _prompts.FolderToPick = null; // cancelled

        await main.AddFolderAsync();

        Assert.StartsWith("Fetched 1 at", main.StatusText);
    }

    // Bug 32

    [Fact]
    public async Task A_repository_removed_during_pull_all_is_not_pulled()
    {
        var runner = new HookedRunner();
        var (main, paths, upstream) = await StartAsync(runner, 2);
        CommitFile(upstream, "new.txt", "new", "New");
        RunGit(upstream, "push");
        var before = Head(paths[1]);
        runner.Before = (folder, command) =>
        {
            if (command == "merge" && folder == main.Repos[0].Path && main.Repos.Count == 2)
            {
                main.RemoveFromList(main.Repos[1]);
            }

            return Task.FromResult<GitResult?>(null);
        };

        await main.PullAllAsync();

        Assert.Equal(_sandbox.RemoteHead(), Head(paths[0]));
        Assert.Equal(before, Head(paths[1]));
        Assert.StartsWith("Pulled 1, skipped 0 (", main.StatusText);
    }

    // Bug 33

    [Fact]
    public async Task A_fetch_that_throws_counts_as_not_fetched()
    {
        var runner = new HookedRunner();
        var (main, _, _) = await StartAsync(runner, 2);
        runner.Before = (folder, command) => command == "fetch" && folder == main.Repos[0].Path
            ? throw new IOException("disk trouble")
            : Task.FromResult<GitResult?>(null);

        await main.PullAllAsync();

        Assert.True(main.Repos[0].CouldNotFetch);
        Assert.Equal("disk trouble", main.Repos[0].Message);
        Assert.StartsWith("Nothing to pull, but 1 couldn't be fetched", main.StatusText);
    }

    // Bug 35

    [Fact]
    public async Task Cancelling_while_files_are_updated_finishes_that_repository_first()
    {
        using var cancel = new CancellationTokenSource();
        var runner = new HookedRunner();
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var me = _sandbox.Clone("me");
        CommitFile(upstream, "new.txt", "new", "New");
        RunGit(upstream, "push");
        runner.Before = (_, command) =>
        {
            if (command == "merge")
            {
                cancel.Cancel(); // Ctrl+C just as git starts writing files
            }

            return Task.FromResult<GitResult?>(null);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new BulkRunner(new GitService(runner)).RunAsync(BulkCommand.Pull, [me], string.Empty, cancel.Token));

        Assert.Equal(_sandbox.RemoteHead(), Head(me));
        Assert.False(File.Exists(Path.Combine(me, ".git", "index.lock")));
        Assert.Equal(0, (await _git.GetStatusAsync(me)).ChangedFiles);
    }

    // Bug 44

    [Fact]
    public async Task The_delete_warning_mentions_commits_that_only_a_tag_holds()
    {
        var repo = _sandbox.CloneWithFirstCommit("one");
        RunGit(repo, "tag", "on-main");
        Assert.DoesNotContain(await _git.GetDeleteWarningsAsync(repo), w => w.Contains("tag"));

        RunGit(repo, "switch", "-c", "x");
        CommitFile(repo, "x.txt", "x", "Experiment");
        RunGit(repo, "tag", "keep");
        RunGit(repo, "switch", "main");
        RunGit(repo, "branch", "-D", "x");

        Assert.Contains(await _git.GetDeleteWarningsAsync(repo), w => w.StartsWith("1 commit is only on a tag"));
    }

    // Bug 45

    [Theory]
    [InlineData("tool")]
    [InlineData("new folder/tool")]
    public async Task Commit_refuses_a_new_folder_that_is_a_repository_of_its_own(string folder)
    {
        var (main, paths, _) = await StartAsync(new GitRunner(), 1);
        main.Features.ShowCommit = true;
        var nested = Path.Combine(paths[0], folder);
        RunGit(paths[0], "init", nested);
        Configure(nested);
        CommitFile(nested, "a.txt", "a", "A");
        var before = Head(paths[0]);
        await main.RefreshAsync();
        _prompts.CommitMessage = "Add tool";

        await main.Repos[0].CommitCommand.ExecuteAsync();

        Assert.True(main.Repos[0].IsError);
        Assert.StartsWith($"{folder}/ is a Git repository of its own", main.Repos[0].Message);
        Assert.Null(_prompts.LastCommitQuestion); // refused before a message was typed
        Assert.False((await _git.CommitAllAsync(paths[0], "Add tool")).Success);
        Assert.Equal(before, Head(paths[0]));

        // Once it is ignored, the rest can be committed.
        WriteFile(paths[0], ".gitignore", "tool/\n");
        var commit = await _git.CommitAllAsync(paths[0], "Ignore the tool");
        Assert.True(commit.Success, commit.Summary);
    }

    // Bug 46

    [Fact]
    public async Task A_dead_extra_remote_does_not_stop_pull_all()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var me = _sandbox.Clone("me");
        RunGit(me, "remote", "add", "old", Path.Combine(_sandbox.Root, "gone.git"));
        CommitFile(upstream, "new.txt", "new", "New");
        RunGit(upstream, "push");

        var outcome = Assert.Single(await new BulkRunner(_git).RunAsync(BulkCommand.Pull, [me], string.Empty));

        Assert.Equal(RepoAction.Pulled, outcome.Action);
        Assert.Contains("not from every remote", outcome.Message);
        Assert.Equal(_sandbox.RemoteHead(), Head(me));
    }

    [Fact]
    public async Task A_dead_origin_still_fails_the_fetch()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var me = _sandbox.Clone("me");
        RunGit(me, "remote", "add", "spare", _sandbox.RemotePath);
        RunGit(me, "remote", "set-url", "origin", Path.Combine(_sandbox.Root, "gone.git"));

        Assert.False((await _git.FetchAsync(me)).Success);
    }

    // Bug 47

    [Fact]
    public async Task The_command_line_reads_the_right_repository_when_a_git_hook_starts_it()
    {
        var hookRepo = _sandbox.CloneWithFirstCommit("hook-repo");
        var asked = _sandbox.Clone("asked");
        RunGit(asked, "switch", "-c", "asked-branch");
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { typeof(RepoDeck.Cli.CliApp).Assembly.Location, "status", "--json", "--repo", asked },
        };
        psi.Environment["GIT_DIR"] = Path.Combine(hookRepo, ".git");
        psi.Environment["GIT_INDEX_FILE"] = Path.Combine(hookRepo, ".git", "index");

        using var process = Process.Start(psi)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.True(process.ExitCode == 0, output + await error);
        Assert.Contains("\"branch\": \"asked-branch\"", output);
        Assert.Contains("\"changed\": 0", output);
    }

    // Bug 49

    private string SingleBranchCloneOnAPublishedBranch(string name)
    {
        var me = Path.Combine(_sandbox.Root, name);
        RunGit(_sandbox.Root, "clone", "--single-branch", "--branch", "main", _sandbox.RemotePath, me);
        Configure(me);
        RunGit(me, "switch", "-c", "feature");
        CommitFile(me, "f.txt", "f", "Feature");
        RunGit(me, "push", "-u", "origin", "feature");
        return me;
    }

    [Fact]
    public async Task A_published_branch_in_a_single_branch_clone_can_be_pulled_and_pushed()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var me = SingleBranchCloneOnAPublishedBranch("me");
        var other = _sandbox.Clone("other");
        RunGit(other, "switch", "feature");
        CommitFile(other, "g.txt", "g", "More");
        RunGit(other, "push");

        var status = await _git.GetStatusAsync(me);
        Assert.Equal("origin/feature", status.Upstream);
        Assert.True(status.UpstreamNotTracked);
        Assert.False(status.UpstreamGone);
        var all = Assert.Single(await new BulkRunner(_git).RunAsync(BulkCommand.Pull, [me], string.Empty));
        Assert.Equal(RepoAction.Skipped, all.Action);

        var pull = await _git.PullAsync(me);
        Assert.True(pull.Success, pull.Summary);
        Assert.Equal(_sandbox.RemoteHead("feature"), Head(me));

        CommitFile(me, "h.txt", "h", "Mine");
        var push = await _git.PushAsync(me);
        Assert.True(push.Success, push.Summary);
        Assert.Equal(Head(me), _sandbox.RemoteHead("feature"));
    }

    [Fact]
    public async Task Push_from_a_single_branch_clone_does_not_bring_back_a_deleted_branch()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var me = SingleBranchCloneOnAPublishedBranch("me");
        RunGit(_sandbox.RemotePath, "branch", "-D", "feature");

        var push = await _git.PushAsync(me);

        Assert.False(push.Success);
        Assert.Empty(RunGit(_sandbox.RemotePath, "branch", "--list", "feature").Trim());
    }

    [Fact]
    public async Task The_row_says_Not_followed_instead_of_Not_published()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var row = new RepoRowViewModel(SingleBranchCloneOnAPublishedBranch("me"), "me", _git, _prompts);

        await row.RefreshAsync();

        Assert.Equal("Not followed", row.UpstreamChipText);
        Assert.False(row.ShowCounts);
        Assert.Equal(PullAllOutcome.Skipped, await row.PullIfSafeAsync());
    }
}
