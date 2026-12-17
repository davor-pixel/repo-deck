using System.Collections.Concurrent;
using System.Diagnostics;
using RepoDeck.Core.Bulk;
using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.Tools;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Tests for the medium bugs found in the second review (bugs 21 to 26).</summary>
public sealed class SecondReviewFixTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public void Dispose() => _sandbox.Dispose();

    private string Projects => Path.Combine(_sandbox.Root, "projects");

    // Bug 21: "Open in VS Code" must not hand a folder name to cmd.exe that it would run as a command.

    [Theory]
    [InlineData(@"C:\Code\R&D")]
    [InlineData(@"C:\Code\tool&calc")]
    [InlineData(@"C:\My Code\100%done")]
    [InlineData(@"C:\Code\a^b")]
    [InlineData(@"C:\Code\wow!")]
    public void A_folder_name_that_cmd_would_act_on_is_not_safe_for_a_batch_file(string folder) =>
        Assert.False(VsCodeCommand.IsSafeForBatchFile(folder));

    [Theory]
    [InlineData(@"C:\Code\repo-deck")]
    [InlineData(@"C:\My Code\some repo (old)")]
    [InlineData(@"D:\work\app_v2.1")]
    public void An_ordinary_folder_name_is_safe_for_a_batch_file(string folder) =>
        Assert.True(VsCodeCommand.IsSafeForBatchFile(folder));

    [Fact]
    public void Code_exe_next_to_the_bin_folder_is_used_instead_of_code_cmd()
    {
        var install = Path.Combine(_sandbox.Root, "Microsoft VS Code");
        Directory.CreateDirectory(Path.Combine(install, "bin"));
        var cmd = Path.Combine(install, "bin", "code.cmd");
        File.WriteAllText(cmd, "@echo off");

        Assert.Null(VsCodeCommand.FindEditorExe(cmd));

        File.WriteAllText(Path.Combine(install, "Code.exe"), string.Empty);
        Assert.Equal(Path.Combine(install, "Code.exe"), VsCodeCommand.FindEditorExe(cmd));
    }

    [Fact]
    public void A_code_exe_on_path_is_used_as_it_is() =>
        Assert.Equal(@"C:\Tools\code.exe", VsCodeCommand.FindEditorExe(@"C:\Tools\code.exe"));

    // Bug 22: RepoDeck's own fetch must notice a remote branch that was deleted, so Push asks first.

    [Fact]
    public async Task Push_after_a_fetch_does_not_recreate_a_remote_branch_deleted_after_a_merge()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = _sandbox.Clone("one");
        RunGit(repo, "switch", "-c", "feature");
        CommitFile(repo, "f.txt", "f", "Feature");
        RunGit(repo, "push", "-u", "origin", "feature");
        RunGit(_sandbox.RemotePath, "branch", "-D", "feature"); // merged and deleted on the server

        var fetch = await _git.FetchAsync(repo);
        Assert.True(fetch.Success, fetch.Summary);
        var status = await _git.GetStatusAsync(repo);
        var push = await _git.PushAsync(repo);

        Assert.True(status.UpstreamGone);
        Assert.False(push.Success);
        Assert.Empty(RunGit(_sandbox.RemotePath, "branch", "--list", "feature").Trim());
    }

    // Bug 24: OneDrive folders carry a cloud flag of the same family as links, but they aren't links.

    [Fact]
    public void A_plain_folder_is_not_a_link() =>
        Assert.False(FileLinks.IsLink(new DirectoryInfo(_sandbox.Root)));

    [Fact]
    public void A_junction_is_still_a_link()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var target = Path.Combine(_sandbox.Root, "target");
        Directory.CreateDirectory(target);
        var link = Path.Combine(_sandbox.Root, "link");
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(link);
        psi.ArgumentList.Add(target);
        using (var process = Process.Start(psi)!)
        {
            process.WaitForExit();
        }

        Assert.True(Directory.Exists(link), "The test could not make a junction.");
        Assert.True(FileLinks.IsLink(new DirectoryInfo(link)));
        Directory.Delete(link);
    }

    // Bug 25: a clone of an empty repository is not "gone", and it is pulled once the remote has commits.

    [Fact]
    public async Task An_empty_clone_is_not_reported_gone_and_is_pulled_once_the_remote_has_commits()
    {
        var empty = _sandbox.Clone("empty"); // the remote has no commits yet
        var before = await _git.GetStatusAsync(empty);
        Assert.False(before.UpstreamGone);

        _sandbox.CloneWithFirstCommit("other"); // someone pushes main
        Assert.True((await _git.FetchAsync(empty)).Success);
        var status = await _git.GetStatusAsync(empty);

        Assert.False(status.UpstreamGone);
        Assert.Equal(0, status.Ahead);
        Assert.Equal(1, status.Behind);
        Assert.Equal(PullDecisionKind.Pull, PullSafety.Evaluate(status).Kind);
        var pull = await _git.PullAsync(empty);
        Assert.True(pull.Success, pull.Summary);
        Assert.Equal(_sandbox.RemoteHead(), Head(empty));
    }

    [Fact]
    public async Task The_command_line_pull_pulls_an_empty_clone_once_the_remote_has_commits()
    {
        var empty = _sandbox.Clone("empty");
        _sandbox.CloneWithFirstCommit("other");

        var outcomes = await new BulkRunner(_git).RunAsync(BulkCommand.Pull, [empty], string.Empty);

        Assert.Equal(RepoAction.Pulled, Assert.Single(outcomes).Action);
    }

    // Bug 26: commits made on a detached HEAD are on no branch and are lost with the folder.

    [Fact]
    public async Task The_delete_warning_counts_commits_on_a_detached_HEAD()
    {
        var repo = _sandbox.CloneWithFirstCommit("one");
        RunGit(repo, "switch", "--detach");
        CommitFile(repo, "d.txt", "d", "Detached work");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        Assert.Contains(warnings, w => w.Contains("1 commit on local branches or the detached HEAD"));
    }

    [Fact]
    public async Task The_delete_warning_does_not_count_a_detached_HEAD_that_is_on_the_remote()
    {
        var repo = _sandbox.CloneWithFirstCommit("one");
        RunGit(repo, "switch", "--detach");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        Assert.DoesNotContain(warnings, w => w.Contains("commit"));
    }

    [Fact]
    public async Task The_delete_warning_still_works_for_a_repository_with_no_commits()
    {
        var empty = _sandbox.Clone("empty");

        var warnings = await _git.GetDeleteWarningsAsync(empty);

        Assert.DoesNotContain(warnings, w => w.StartsWith("Couldn't read", StringComparison.Ordinal));
    }

    // Bug 23: Fetch all and Pull all started right after the window got focus must not skip rows.

    private sealed class HoldingRunner : IGitRunner
    {
        private readonly GitRunner _real = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new();
        private readonly ConcurrentDictionary<string, int> _entered = new();

        public void Hold(string command) =>
            _gates[command] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release(string command) => _gates[command].TrySetResult();

        public int Entered(string command) => _entered.GetValueOrDefault(command);

        public async Task WaitForCallsAsync(string command, int count)
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while (Entered(command) < count)
            {
                Assert.True(DateTime.UtcNow < until, $"Timed out waiting for {count} '{command}' calls.");
                await Task.Delay(5);
            }
        }

        public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null)
        {
            var command = args[0];
            _entered.AddOrUpdate(command, 1, (_, n) => n + 1);
            if (_gates.TryGetValue(command, out var gate))
            {
                await gate.Task;
            }

            return await _real.RunAsync(workingDirectory, args, cancellationToken, timeout);
        }
    }

    private async Task<(MainViewModel Main, HoldingRunner Runner, string[] Paths, string Upstream)> StartAsync(int repoCount)
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        Directory.CreateDirectory(Projects);
        var paths = Enumerable.Range(0, repoCount).Select(i =>
        {
            var path = Path.Combine(Projects, $"repo{(char)('a' + i)}");
            RunGit(Projects, "clone", _sandbox.RemotePath, path);
            Configure(path);
            return path;
        }).ToArray();
        var settings = new AppSettings { RootFolder = Projects, AutoFetch = false, Repositories = [.. paths] };
        var runner = new HoldingRunner();
        var main = new MainViewModel(new GitService(runner), _prompts, settings, null);
        await main.InitializeAsync();
        return (main, runner, paths, upstream);
    }

    private static async Task<Task> StartFocusRefreshAndHoldItAsync(MainViewModel main, HoldingRunner runner, int rows)
    {
        await Task.Delay(3100); // the focus refresh runs at most every 3 seconds
        var statusCalls = runner.Entered("status");
        runner.Hold("status");
        var refresh = main.RefreshLocalAsync();
        await runner.WaitForCallsAsync("status", statusCalls + rows);
        return refresh;
    }

    [Fact]
    public async Task Fetch_all_right_after_the_focus_refresh_fetches_every_row()
    {
        var (main, runner, _, _) = await StartAsync(2);
        var focusRefresh = await StartFocusRefreshAndHoldItAsync(main, runner, 2);

        var fetch = main.FetchAllAsync();
        runner.Release("status");
        await Task.WhenAll(focusRefresh, fetch);

        Assert.Equal(2, runner.Entered("fetch"));
        Assert.DoesNotContain("busy", main.StatusText);
    }

    [Fact]
    public async Task Pull_all_right_after_the_focus_refresh_pulls_every_row_that_is_behind()
    {
        var (main, runner, paths, upstream) = await StartAsync(2);
        CommitFile(upstream, "new.txt", "n", "New upstream commit");
        RunGit(upstream, "push");
        var focusRefresh = await StartFocusRefreshAndHoldItAsync(main, runner, 2);

        var pull = main.PullAllAsync();
        runner.Release("status");
        await Task.WhenAll(focusRefresh, pull);

        Assert.StartsWith("Pulled 2, skipped 0", main.StatusText);
        Assert.All(paths, p => Assert.Equal(_sandbox.RemoteHead(), Head(p)));
    }

    [Fact]
    public async Task Refresh_right_after_the_focus_refresh_reads_every_row()
    {
        var (main, runner, _, _) = await StartAsync(2);
        var focusRefresh = await StartFocusRefreshAndHoldItAsync(main, runner, 2);
        var statusCalls = runner.Entered("status");

        var refresh = main.RefreshAsync();
        runner.Release("status");
        await Task.WhenAll(focusRefresh, refresh);

        Assert.Equal(statusCalls + 2, runner.Entered("status"));
    }
}
