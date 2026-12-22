using System.Collections.Concurrent;
using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>
/// The top-bar buttons while a fetch of all repositories is running: what stays usable, what waits,
/// and what the window shows when two things finish in either order.
/// </summary>
public sealed class TopBarTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public TopBarTests() => _sandbox.CloneWithFirstCommit("upstream");

    public void Dispose() => _sandbox.Dispose();

    private string Projects => Path.Combine(_sandbox.Root, "projects");

    /// <summary>Runs real git, but can hold every call of one git command open until released, and can throw for one.</summary>
    private sealed class HoldingRunner : IGitRunner
    {
        private readonly GitRunner _real = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new();
        private readonly ConcurrentDictionary<string, int> _entered = new();
        private string? _throwOn;

        public List<string> Calls { get; } = [];

        public void Hold(string command) =>
            _gates[command] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release(string command) => _gates[command].TrySetResult();

        public void ThrowOn(string command) => _throwOn = command;

        public int Count(string command)
        {
            lock (Calls)
            {
                return Calls.Count(c => c == command);
            }
        }

        public async Task WaitForCallsAsync(string command, int count)
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while (_entered.GetValueOrDefault(command) < count)
            {
                Assert.True(DateTime.UtcNow < until, $"Timed out waiting for {count} '{command}' calls.");
                await Task.Delay(5);
            }
        }

        public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null)
        {
            var command = args[0];
            lock (Calls)
            {
                Calls.Add(command);
            }

            _entered.AddOrUpdate(command, 1, (_, n) => n + 1);
            if (_gates.TryGetValue(command, out var gate))
            {
                await gate.Task;
            }

            if (_throwOn == command)
            {
                throw new InvalidOperationException("boom");
            }

            return await _real.RunAsync(workingDirectory, args, cancellationToken, timeout);
        }
    }

    private string NewRepo(string parent, string name)
    {
        Directory.CreateDirectory(parent);
        var path = Path.Combine(parent, name);
        RunGit(parent, "clone", _sandbox.RemotePath, path);
        Configure(path);
        return path;
    }

    private async Task<(MainViewModel Main, HoldingRunner Runner, AppSettings Settings)> StartAsync(
        int repoCount, Func<IReadOnlyList<string>>? searchRoots = null)
    {
        var paths = Enumerable.Range(0, repoCount).Select(i => NewRepo(Projects, $"repo{(char)('a' + i)}")).ToArray();
        var settings = new AppSettings { RootFolder = Projects, AutoFetch = false, Repositories = [.. paths] };
        var runner = new HoldingRunner();
        var main = new MainViewModel(new GitService(runner), _prompts, settings, null, searchRoots: searchRoots);
        await main.InitializeAsync();
        return (main, runner, settings);
    }

    /// <summary>Holds the fetch of every row open and returns the running Fetch all.</summary>
    private static async Task<Task> StartHeldFetchAsync(MainViewModel main, HoldingRunner runner, int rowsExpectedToStart)
    {
        runner.Hold("fetch");
        var fetch = main.FetchAllAsync();
        await runner.WaitForCallsAsync("fetch", rowsExpectedToStart);
        return fetch;
    }

    private static void AssertNothingBusy(MainViewModel main)
    {
        Assert.False(main.IsBusy);
        Assert.False(main.IsFetching);
        Assert.False(main.IsCloning);
        Assert.All(main.Repos, r => Assert.False(r.IsBusy));
    }

    // ---- which buttons wait ----

    [Fact]
    public async Task During_a_fetch_only_Fetch_all_and_Pull_all_wait()
    {
        var (main, runner, _) = await StartAsync(2);

        var fetch = await StartHeldFetchAsync(main, runner, 2);

        Assert.True(main.IsFetching);
        Assert.False(main.IsBusy);
        Assert.True(main.AddFolderCommand.CanExecute(null));
        Assert.True(main.FindReposCommand.CanExecute(null));
        Assert.True(main.CloneCommand.CanExecute(null));
        Assert.True(main.RefreshCommand.CanExecute(null));
        Assert.True(main.ChangeCloneFolderCommand.CanExecute(null));
        Assert.False(main.FetchAllCommand.CanExecute(null));
        Assert.False(main.PullAllCommand.CanExecute(null));

        runner.Release("fetch");
        await fetch;

        Assert.True(main.FetchAllCommand.CanExecute(null));
        Assert.True(main.PullAllCommand.CanExecute(null));
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task During_Pull_all_everything_stays_disabled_as_before()
    {
        var (main, runner, _) = await StartAsync(2);
        runner.Hold("fetch");

        var pull = main.PullAllCommand.ExecuteAsync();
        await runner.WaitForCallsAsync("fetch", 2);

        Assert.True(main.IsBusy);
        Assert.True(main.IsFetching);
        foreach (var command in new[]
                 {
                     main.FetchAllCommand, main.PullAllCommand, main.RefreshCommand, main.CloneCommand,
                     main.AddFolderCommand, main.FindReposCommand, main.ChangeCloneFolderCommand,
                 })
        {
            Assert.False(command.CanExecute(null));
        }

        runner.Release("fetch");
        await pull;

        AssertNothingBusy(main);
        Assert.True(main.PullAllCommand.CanExecute(null));
        Assert.StartsWith("Everything is up to date", main.StatusText);
    }

    [Fact]
    public async Task During_a_refresh_the_list_buttons_wait_but_a_fetch_is_not_started_either()
    {
        var (main, runner, _) = await StartAsync(2);
        runner.Hold("status");

        var refresh = main.RefreshCommand.ExecuteAsync();
        await runner.WaitForCallsAsync("status", 1);

        Assert.True(main.IsBusy);
        Assert.False(main.IsFetching);
        Assert.False(main.RefreshCommand.CanExecute(null));
        Assert.False(main.AddFolderCommand.CanExecute(null));
        Assert.False(main.CloneCommand.CanExecute(null));
        Assert.False(main.FetchAllCommand.CanExecute(null));
        Assert.False(main.PullAllCommand.CanExecute(null));
        var statusCalls = runner.Count("status");

        await main.RefreshAsync(); // a second refresh at once is ignored
        await main.FetchAllAsync();
        await main.PullAllAsync();
        Assert.Equal(statusCalls, runner.Count("status"));
        Assert.Equal(0, runner.Count("fetch"));

        runner.Release("status");
        await refresh;

        AssertNothingBusy(main);
    }

    [Fact]
    public async Task Two_fetches_never_run_at_once_and_a_background_tick_skips()
    {
        var (main, runner, _) = await StartAsync(2);
        main.Features.AutoFetch = true;
        var fetch = await StartHeldFetchAsync(main, runner, 2);

        await main.FetchAllAsync();
        await main.AutoFetchTickAsync();
        await main.RefreshLocalAsync();

        Assert.Equal(2, runner.Count("fetch"));
        Assert.True(main.IsFetching);

        runner.Release("fetch");
        await fetch;
        Assert.Equal(2, runner.Count("fetch"));
        AssertNothingBusy(main);
    }

    // ---- interleavings ----

    [Fact]
    public async Task Add_folder_during_a_fetch_adds_a_sorted_row_and_leaves_the_fetching_rows_alone()
    {
        var (main, runner, settings) = await StartAsync(2);
        var before = main.Repos.ToList();
        var added = NewRepo(Projects, "repo0-new"); // sorts before repoa
        var fetch = await StartHeldFetchAsync(main, runner, 2);
        _prompts.FolderToPick = added;

        await main.AddFolderCommand.ExecuteAsync();

        Assert.Equal(3, main.Repos.Count);
        Assert.Equal("repo0-new", main.Repos[0].Name);
        Assert.Same(before[0], main.Repos[1]);
        Assert.Same(before[1], main.Repos[2]);
        Assert.True(before[0].IsBusy);
        Assert.True(before[1].IsBusy);
        Assert.False(main.Repos[0].IsBusy);
        Assert.Contains(RepoPathsNormalized(added), settings.Repositories!);
        Assert.Equal(2, runner.Count("fetch")); // the old rows were not run again, the new one is not in this fetch
        Assert.True(main.IsFetching);
        Assert.False(main.IsBusy);
        Assert.Equal($"Added {main.Repos[0].Path}", main.StatusText); // not "Fetching…" while the add is the news

        runner.Release("fetch");
        await fetch;

        Assert.Equal(2, runner.Count("fetch"));
        Assert.StartsWith("Fetched 2 at", main.StatusText); // the new row was not fetched, so it is not counted
        Assert.False(main.Repos[0].IsError);
        AssertNothingBusy(main);
    }

    private static string RepoPathsNormalized(string path) => RepoDeck.Core.Scanning.RepoPaths.Normalize(path);

    [Fact]
    public async Task Find_repos_during_a_fetch_adds_the_rows_without_touching_the_running_ones()
    {
        var elsewhere = Path.Combine(_sandbox.Root, "elsewhere");
        var (main, runner, _) = await StartAsync(2, () => [elsewhere]);
        var found = NewRepo(elsewhere, "found");
        var before = main.Repos.ToList();
        var fetch = await StartHeldFetchAsync(main, runner, 2);

        await main.FindReposCommand.ExecuteAsync();

        Assert.Equal(3, main.Repos.Count);
        Assert.Equal(["found", "repoa", "repob"], main.Repos.Select(r => r.Name).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains(main.Repos, r => r.Path == RepoPathsNormalized(found));
        Assert.True(before.All(r => main.Repos.Contains(r)));
        Assert.Equal(2, runner.Count("fetch"));
        Assert.Equal("Added 1 repository", main.StatusText);

        runner.Release("fetch");
        await fetch;

        Assert.StartsWith("Fetched 2 at", main.StatusText);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task Clone_during_a_fetch_adds_the_new_row_and_marks_it_cloned()
    {
        var (main, runner, _) = await StartAsync(2);
        var before = main.Repos.ToList();
        var fetch = await StartHeldFetchAsync(main, runner, 2);
        _prompts.Clone = new CloneRequest(_sandbox.RemotePath, "repo0-cloned");

        await main.CloneCommand.ExecuteAsync();

        Assert.Equal(3, main.Repos.Count);
        Assert.Equal("repo0-cloned", main.Repos[0].Name);
        Assert.Equal("Cloned", main.Repos[0].Message);
        Assert.Same(before[0], main.Repos[1]);
        Assert.Equal(2, runner.Count("fetch"));
        Assert.False(main.IsBusy);
        Assert.True(main.IsFetching);

        runner.Release("fetch");
        await fetch;

        Assert.StartsWith("Fetched 2 at", main.StatusText);
        Assert.Equal("Cloned", main.Repos[0].Message); // the fetch did not touch the new row
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task Refresh_during_a_fetch_leaves_the_rows_of_the_fetch_alone_and_ends_clean()
    {
        var (main, runner, _) = await StartAsync(2);
        var before = main.Repos.ToList();
        var statusCallsBefore = runner.Count("status");
        var fetch = await StartHeldFetchAsync(main, runner, 2);

        await main.RefreshCommand.ExecuteAsync();

        Assert.Equal(statusCallsBefore, runner.Count("status")); // nothing was read twice
        Assert.True(main.IsFetching);
        Assert.False(main.IsBusy);
        Assert.Equal("Fetching 2 repositories…", main.StatusText); // still true, so the refresh did not replace it
        Assert.True(before.All(r => r.IsBusy));

        runner.Release("fetch");
        await fetch;

        Assert.StartsWith("Fetched 2 at", main.StatusText);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task A_fetch_does_not_wait_for_a_row_that_has_the_commit_window_open()
    {
        var (main, runner, _) = await StartAsync(2);
        main.Features.ShowCommit = true;
        var row = main.Repos[0];
        File.WriteAllText(Path.Combine(row.Path, "new.txt"), "x");
        await row.RefreshAsync();
        var finishedWhileOpen = false;
        var statusWhileOpen = string.Empty;
        _prompts.CommitMessage = "Add new.txt";
        _prompts.WhileAskingCommitMessage = () =>
        {
            // The background fetch comes by while the Commit window is open.
            finishedWhileOpen = main.FetchAllAsync().Wait(TimeSpan.FromSeconds(20));
            statusWhileOpen = main.StatusText;
        };

        await row.CommitCommand.ExecuteAsync();
        await row.CurrentOperation;
        _prompts.WhileAskingCommitMessage = null;

        Assert.True(finishedWhileOpen, "Fetch all waited for the Commit window to close.");
        Assert.EndsWith("; 1 busy, not fetched", statusWhileOpen);
        Assert.Equal(1, runner.Count("fetch"));
        Assert.Equal("Committed", row.Message);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task Rows_that_are_busy_with_something_else_are_reported_as_not_fetched()
    {
        var (main, runner, _) = await StartAsync(2);
        var busyRow = main.Repos[0];
        runner.Hold("status");
        var busy = busyRow.RefreshAsync(); // the row is in the middle of something when the fetch comes by
        await runner.WaitForCallsAsync("status", 1);

        var fetch = main.FetchAllAsync();
        runner.Release("status");
        await fetch;
        await busy;

        Assert.Equal(1, runner.Count("fetch"));
        Assert.StartsWith("Fetched at ", main.StatusText);
        Assert.EndsWith("; 1 busy, not fetched", main.StatusText);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task A_row_removed_while_it_waits_for_its_turn_is_not_fetched()
    {
        var (main, runner, settings) = await StartAsync(5); // four git calls at a time: the fifth row waits
        var fetch = await StartHeldFetchAsync(main, runner, 4);
        var waiting = main.Repos.Single(r => !r.IsBusy);

        main.RemoveFromList(waiting);
        runner.Release("fetch");
        await fetch;

        Assert.Equal(4, runner.Count("fetch"));
        Assert.Equal(4, main.Repos.Count);
        Assert.Equal(4, settings.Repositories!.Count);
        Assert.StartsWith("Fetched 4 at", main.StatusText);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task A_row_removed_in_the_middle_of_its_fetch_is_not_counted_and_nothing_throws()
    {
        var (main, runner, _) = await StartAsync(3);
        var fetch = await StartHeldFetchAsync(main, runner, 3);
        var removed = main.Repos[1];

        main.RemoveFromList(removed);
        runner.Release("fetch");
        await fetch;

        Assert.DoesNotContain(removed, main.Repos);
        Assert.StartsWith("Fetched 2 at", main.StatusText);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task A_fetch_that_ends_first_does_not_hide_a_clone_that_is_still_running()
    {
        var (main, runner, _) = await StartAsync(2);
        var fetch = await StartHeldFetchAsync(main, runner, 2);
        runner.Hold("clone");
        _prompts.Clone = new CloneRequest(_sandbox.RemotePath, "repo0-cloned");
        var clone = main.CloneCommand.ExecuteAsync();
        await runner.WaitForCallsAsync("clone", 1);
        Assert.StartsWith("Cloning", main.StatusText);

        runner.Release("fetch");
        await fetch;

        Assert.StartsWith("Cloning", main.StatusText); // still true: the clone is running
        Assert.False(main.IsFetching);
        Assert.True(main.IsBusy);

        runner.Release("clone");
        await clone;

        Assert.StartsWith("Cloned repo0-cloned", main.StatusText);
        Assert.DoesNotContain("Fetching", main.StatusText);
        Assert.Equal(3, main.Repos.Count);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task A_clone_that_ends_first_leaves_the_fetch_text_until_the_fetch_ends()
    {
        var (main, runner, _) = await StartAsync(2);
        var fetch = await StartHeldFetchAsync(main, runner, 2);
        _prompts.Clone = new CloneRequest(_sandbox.RemotePath, "repo0-cloned");
        await main.CloneCommand.ExecuteAsync();
        Assert.StartsWith("Cloned repo0-cloned", main.StatusText);

        runner.Release("fetch");
        await fetch;

        Assert.StartsWith("Fetched 2 at", main.StatusText);
        Assert.DoesNotContain("Fetching", main.StatusText);
        AssertNothingBusy(main);
    }

    [Fact]
    public async Task A_refresh_that_ends_after_the_fetch_writes_the_last_text()
    {
        var (main, runner, _) = await StartAsync(2);
        runner.Hold("status");
        var refresh = main.RefreshAsync();
        await runner.WaitForCallsAsync("status", 1);
        Assert.True(main.IsBusy);

        runner.Release("status");
        await refresh;

        Assert.Equal("2 repositories", main.StatusText);
        AssertNothingBusy(main);
    }

    // ---- flags always end false ----

    [Fact]
    public async Task Flags_end_false_when_an_operation_throws()
    {
        var (main, runner, _) = await StartAsync(2);
        _prompts.FolderToPick = Projects;
        runner.ThrowOn("rev-parse");

        await Assert.ThrowsAsync<InvalidOperationException>(() => main.AddFolderAsync());

        AssertNothingBusy(main);
        Assert.True(main.AddFolderCommand.CanExecute(null));
        Assert.True(main.FetchAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task Flags_end_false_when_a_clone_throws()
    {
        var (main, runner, _) = await StartAsync(1);
        _prompts.Clone = new CloneRequest(_sandbox.RemotePath, "repo0-cloned");
        runner.ThrowOn("clone");

        await Assert.ThrowsAnyAsync<Exception>(() => main.CloneAsync());

        AssertNothingBusy(main);
        Assert.True(main.CloneCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_fetch_where_every_git_call_throws_still_ends_clean()
    {
        var (main, runner, _) = await StartAsync(2);
        runner.ThrowOn("fetch");

        await main.FetchAllAsync();

        AssertNothingBusy(main);
        Assert.True(main.FetchAllCommand.CanExecute(null));
        Assert.Contains("; 2 failed (see the red rows)", main.StatusText);
        Assert.All(main.Repos, r => Assert.True(r.IsError)); // each row shows the exception text
    }
}
