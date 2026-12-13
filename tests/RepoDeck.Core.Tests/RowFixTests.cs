using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Tests for the row bugs: one operation at a time, push messages, lazy branch list, untracked folders.</summary>
public sealed class RowFixTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public void Dispose() => _sandbox.Dispose();

    /// <summary>Records every git call and can hold the next "status" call open.</summary>
    private sealed class SpyRunner : IGitRunner
    {
        private readonly GitRunner _inner = new();
        private TaskCompletionSource? _release;
        private TaskCompletionSource? _entered;
        private TaskCompletionSource? _armed;

        public List<string> Commands { get; } = [];

        public int Count(string command) => Commands.Count(c => c == command);

        /// <summary>The next "status" call starts, then waits until <see cref="Release"/>.</summary>
        public Task HoldNextStatus()
        {
            _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _armed = _release;
            _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _entered.Task;
        }

        public void Release() => _armed!.SetResult();

        public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null)
        {
            lock (Commands)
            {
                Commands.Add(args[0]);
            }

            if (args[0] == "status" && _release is { } release)
            {
                var entered = _entered!;
                _release = null;
                entered.SetResult();
                await release.Task;
            }

            return await _inner.RunAsync(workingDirectory, args, cancellationToken, timeout);
        }
    }

    private (RepoRowViewModel Row, SpyRunner Spy, GitService Git) MakeRow(string path)
    {
        var spy = new SpyRunner();
        var git = new GitService(spy);
        var features = new FeatureToggles(new AppSettings { ShowPush = true, ShowCommit = true });
        return (new RepoRowViewModel(path, Path.GetFileName(path), git, _prompts, features), spy, git);
    }

    // BUG 5

    [Fact]
    public async Task Background_refresh_and_fetch_skip_a_row_that_is_showing_the_commit_dialog()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        var (row, spy, _) = MakeRow(a);
        await row.RefreshAsync();
        var busyDuringPrompt = false;
        var callsDuringPrompt = -1;
        _prompts.CommitMessage = "Add x";
        _prompts.WhileAskingCommitMessage = () =>
        {
            var before = spy.Commands.Count;
            var refresh = row.RefreshAsync(keepResult: true);
            var fetch = row.FetchAsync(keepResult: true);
            busyDuringPrompt = row.IsBusy;
            callsDuringPrompt = spy.Commands.Count - before;
            // They hand back the commit operation that is still running instead of starting anything.
            Assert.False(refresh.IsCompleted);
            Assert.Same(row.CurrentOperation, refresh);
            Assert.Same(row.CurrentOperation, fetch);
        };

        await row.CommitCommand.ExecuteAsync();
        await row.CurrentOperation;

        Assert.True(busyDuringPrompt);
        Assert.Equal(0, callsDuringPrompt);
        Assert.Equal("Committed", row.Message);
        Assert.Equal(0, row.ChangedFiles);
        Assert.False(row.IsBusy);
    }

    [Fact]
    public async Task Row_is_not_busy_after_the_commit_dialog_is_cancelled()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        var (row, _, _) = MakeRow(a);
        await row.RefreshAsync();
        _prompts.CommitMessage = null;

        await row.CommitCommand.ExecuteAsync();

        Assert.False(row.IsBusy);
        Assert.Equal(1, row.ChangedFiles);
    }

    [Fact]
    public async Task A_branch_switch_asked_for_during_a_background_refresh_waits_and_the_row_stays_busy()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "-c", "feature");
        CommitFile(a, "f.txt", "f", "Feature");
        RunGit(a, "switch", "main");
        var (row, spy, git) = MakeRow(a);
        await row.RefreshAsync();
        await row.LoadBranchesAsync();
        var feature = row.Branches.Single(b => b.DisplayName == "feature");
        var busyChanges = new List<bool>();
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RepoRowViewModel.IsBusy))
            {
                busyChanges.Add(row.IsBusy);
            }
        };

        var entered = spy.HoldNextStatus();
        var refresh = row.RefreshAsync(keepResult: true);
        await entered;
        Assert.True(row.IsBusy);

        row.SelectedBranch = feature; // the user's request arrives while the refresh is still running
        await Task.Delay(100);
        Assert.Equal(0, spy.Count("switch"));
        Assert.True(row.IsBusy);
        Assert.False(refresh.IsCompleted);

        spy.Release();
        await row.CurrentOperation;

        Assert.Equal(1, spy.Count("switch"));
        Assert.Equal("feature", (await git.GetStatusAsync(a)).Branch);
        Assert.Equal("Switched to feature", row.Message);
        Assert.False(row.IsBusy);
        Assert.Equal([true, false], busyChanges); // busy from the first operation to the end of the last, once
    }

    // BUG 9

    [Fact]
    public async Task Push_with_nothing_to_push_says_so_and_is_not_an_error()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var (row, _, _) = MakeRow(a);
        await row.RefreshAsync();

        await row.PushCommand.ExecuteAsync();

        Assert.Equal("Nothing to push", row.Message);
        Assert.False(row.IsError);
    }

    [Fact]
    public async Task Push_that_sends_commits_still_says_pushed()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        CommitFile(a, "x.txt", "x", "X");
        var (row, _, _) = MakeRow(a);
        await row.RefreshAsync();

        await row.PushCommand.ExecuteAsync();

        Assert.Equal("Pushed", row.Message);
        Assert.False(row.IsError);
    }

    [Fact]
    public async Task Rejected_push_tells_the_row_to_pull_first()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var b = _sandbox.Clone("b");
        CommitFile(a, "a.txt", "a", "From A");
        RunGit(a, "push");
        CommitFile(b, "b.txt", "b", "From B");
        var (row, _, _) = MakeRow(b);
        await row.RefreshAsync();

        await row.PushCommand.ExecuteAsync();

        Assert.True(row.IsError);
        Assert.Equal("The remote has new commits that you don't have yet. Pull first, then push. Nothing was pushed.", row.Message);
    }

    // BUG 13

    [Fact]
    public async Task Refresh_runs_git_status_only_and_the_dropdown_still_has_the_current_branch()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var (row, spy, _) = MakeRow(a);

        await row.RefreshAsync();
        await row.RefreshAsync();

        Assert.Equal(["status", "status"], spy.Commands);
        Assert.Equal("main", Assert.Single(row.Branches).DisplayName);
        Assert.Equal(row.Branches[0], row.SelectedBranch);
    }

    [Fact]
    public async Task Branch_list_loads_when_the_dropdown_opens_and_again_only_after_something_changed_it()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "branch", "other");
        var (row, spy, _) = MakeRow(a);
        await row.RefreshAsync();

        await row.LoadBranchesAsync();
        await row.LoadBranchesAsync();
        await row.RefreshAsync(keepResult: true); // what happens when the window gets focus
        await row.LoadBranchesAsync();

        Assert.Equal(1, spy.Count("for-each-ref"));
        Assert.Equal(["main", "other"], row.Branches.Select(b => b.DisplayName).Order());
        Assert.Equal("main", row.SelectedBranch?.DisplayName);

        RunGit(a, "branch", "third");
        await row.FetchAsync(); // a fetch can bring new branches

        // The last list stays on screen (an open dropdown must not shrink) until it is read again.
        Assert.Equal(["main", "other"], row.Branches.Select(b => b.DisplayName).Order());
        await row.LoadBranchesAsync();

        Assert.Equal(2, spy.Count("for-each-ref"));
        Assert.Contains(row.Branches, b => b.DisplayName == "third");

        // Pressing Refresh also makes the next open read the list again.
        RunGit(a, "branch", "fourth");
        await row.RefreshAsync();
        await row.LoadBranchesAsync();
        Assert.Equal(3, spy.Count("for-each-ref"));
        Assert.Contains(row.Branches, b => b.DisplayName == "fourth");
    }

    [Fact]
    public async Task Failed_switch_puts_the_old_selection_back_after_the_list_was_loaded_lazily()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "-c", "other");
        CommitFile(a, "README.md", "other version\n", "Change on other");
        RunGit(a, "switch", "main");
        WriteFile(a, "README.md", "my unsaved work\n");
        var (row, _, git) = MakeRow(a);
        await row.RefreshAsync();
        await row.LoadBranchesAsync();

        row.SelectedBranch = row.Branches.Single(b => b.DisplayName == "other");
        await row.CurrentOperation;

        Assert.True(row.IsError);
        Assert.Equal("main", row.SelectedBranch?.DisplayName);
        Assert.Equal("main", (await git.GetStatusAsync(a)).Branch);
    }

    [Fact]
    public async Task Detached_head_placeholder_is_shown_before_and_after_the_list_is_loaded()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "--detach", "HEAD");
        var (row, _, _) = MakeRow(a);

        await row.RefreshAsync();
        Assert.Equal(BranchKind.Detached, row.SelectedBranch?.Kind);
        Assert.Contains(BranchOption.DetachedPlaceholder, row.Branches);

        await row.LoadBranchesAsync();
        Assert.Equal(BranchKind.Detached, row.SelectedBranch?.Kind);
        Assert.Equal(BranchOption.DetachedPlaceholder, row.Branches[0]);
        Assert.Contains(row.Branches, b => b.DisplayName == "main");
    }

    // BUG 20

    [Fact]
    public async Task A_new_folder_with_several_files_counts_as_one_change()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "newdir/one.txt", "1");
        WriteFile(a, "newdir/two.txt", "2");
        WriteFile(a, "newdir/deeper/three.txt", "3");

        var git = new GitService(new GitRunner());
        Assert.Equal(1, (await git.GetStatusAsync(a)).ChangedFiles);

        WriteFile(a, "loose.txt", "x");
        Assert.Equal(2, (await git.GetStatusAsync(a)).ChangedFiles);

        // Commit still takes every file in the folder.
        var commit = await git.CommitAllAsync(a, "Add folder");
        Assert.True(commit.Success, commit.Summary);
        Assert.Equal(0, (await git.GetStatusAsync(a)).ChangedFiles);
        Assert.Contains("newdir/deeper/three.txt", RunGit(a, "ls-files"));
    }
}
