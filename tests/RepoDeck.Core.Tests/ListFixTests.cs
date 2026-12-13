using System.Diagnostics;
using RepoDeck.Core.Git;
using RepoDeck.Core.Scanning;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Tests for the list bugs: refresh keeps rows, clone can be cancelled and cleaned up, bin and packages are searched.</summary>
public sealed class ListFixTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public ListFixTests() => _sandbox.CloneWithFirstCommit("upstream");

    public void Dispose() => _sandbox.Dispose();

    private string Projects => Path.Combine(_sandbox.Root, "projects");
    private string Elsewhere => Path.Combine(_sandbox.Root, "elsewhere");

    private string CloneInto(string parent, string name)
    {
        Directory.CreateDirectory(parent);
        var path = Path.Combine(parent, name);
        RunGit(parent, "clone", _sandbox.RemotePath, path);
        Configure(path);
        return path;
    }

    private async Task<MainViewModel> StartAsync(AppSettings settings, GitService? git = null)
    {
        var main = new MainViewModel(git ?? new GitService(new GitRunner()), _prompts, settings, null);
        await main.InitializeAsync();
        return main;
    }

    private AppSettings SettingsWith(params string[] repositories) =>
        new() { RootFolder = Projects, AutoFetch = false, Repositories = [.. repositories] };

    // ---- Bug 12: refresh reconciles rows ----

    [Fact]
    public async Task Refresh_keeps_the_same_row_objects_and_clears_their_result_lines()
    {
        var one = CloneInto(Projects, "one");
        var two = CloneInto(Projects, "two");
        var main = await StartAsync(SettingsWith(one, two));
        var rows = main.Repos.ToList();
        rows[0].MarkCloned();
        Assert.Equal("Cloned", rows[0].Message);

        await main.RefreshAsync();

        Assert.Equal(rows.Count, main.Repos.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.Same(rows[i], main.Repos[i]);
        }

        Assert.Equal(string.Empty, rows[0].Message);
    }

    [Fact]
    public async Task Adding_a_repository_keeps_the_other_rows_and_their_result_lines()
    {
        var one = CloneInto(Projects, "one");
        var main = await StartAsync(SettingsWith(one));
        var first = Assert.Single(main.Repos);
        first.MarkCloned();
        var added = CloneInto(Projects, "zzz-new");

        var count = await main.AddRepositoriesAsync([added]);

        Assert.Equal(1, count);
        Assert.Equal(2, main.Repos.Count);
        Assert.Same(first, main.Repos[0]);
        Assert.Equal("zzz-new", main.Repos[1].Name);
        Assert.Equal("Cloned", first.Message);
        Assert.NotNull(main.Repos[1].Status);
    }

    [Fact]
    public async Task New_rows_are_sorted_in_by_name_and_all_three_views_show_the_same_rows()
    {
        var b = CloneInto(Projects, "b");
        var d = CloneInto(Projects, "d");
        var main = await StartAsync(SettingsWith(b, d));
        var bRow = main.Repos[0];
        var dRow = main.Repos[1];
        var c = CloneInto(Projects, "c");

        await main.AddRepositoriesAsync([c]);

        Assert.Equal(["b", "c", "d"], main.Repos.Select(r => r.Name));
        Assert.Same(bRow, main.Repos[0]);
        Assert.Same(dRow, main.Repos[2]);

        foreach (var view in new[] { RepoView.Flat, RepoView.Folder, RepoView.Custom })
        {
            main.Features.View = view;
            var shown = view == RepoView.Flat ? main.Repos.ToList() : main.Groups.SelectMany(g => g.Rows).ToList();
            Assert.Equal(3, shown.Count);
            Assert.All(shown, r => Assert.Contains(r, main.Repos));
            Assert.Equal(main.Repos.Count, shown.Distinct().Count());
        }
    }

    [Fact]
    public async Task A_row_whose_path_left_the_list_is_dropped_and_the_others_stay()
    {
        var one = CloneInto(Projects, "one");
        var two = CloneInto(Projects, "two");
        var settings = SettingsWith(one, two);
        var main = await StartAsync(settings);
        var keep = main.Repos.Single(r => r.Name == "two");
        main.Features.View = RepoView.Folder;

        settings.Repositories!.RemoveAll(p => RepoPaths.Same(p, one));
        await main.RefreshAsync();

        Assert.Same(keep, Assert.Single(main.Repos));
        Assert.Same(keep, Assert.Single(main.Groups.SelectMany(g => g.Rows)));
    }

    [Fact]
    public async Task A_changed_display_name_is_updated_on_the_same_row()
    {
        var api = CloneInto(Projects, "api");
        var main = await StartAsync(SettingsWith(api));
        var row = Assert.Single(main.Repos);
        Assert.Equal("api", row.Name);
        var changes = new List<string?>();
        row.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var twin = CloneInto(Path.Combine(_sandbox.Root, "work"), "api");

        await main.AddRepositoriesAsync([twin]);

        Assert.Same(row, main.Repos.Single(r => r.Path == api));
        Assert.Equal("api (projects)", row.Name);
        Assert.Contains(nameof(RepoRowViewModel.Name), changes);
        Assert.Equal(["api (projects)", "api (work)"], main.Repos.Select(r => r.Name));
    }

    [Fact]
    public async Task Refreshing_twice_does_not_double_up_row_events()
    {
        var one = CloneInto(Projects, "one");
        var two = CloneInto(Projects, "two");
        var settings = SettingsWith(one, two);
        var main = await StartAsync(settings);
        await main.RefreshAsync();
        await main.RefreshAsync();
        var row = main.Repos.Single(r => r.Name == "one");
        var statusChanges = 0;
        main.PropertyChanged += (_, e) => statusChanges += e.PropertyName == nameof(MainViewModel.StatusText) ? 1 : 0;

        await row.RemoveFromListCommand.ExecuteAsync();

        Assert.Equal(1, statusChanges);
        Assert.Single(main.Repos);
        Assert.Equal([two], settings.Repositories!);
    }

    // ---- Bug 18: cancel and clean up a clone ----

    /// <summary>Behaves like git for everything but "clone", which it hands to the test.</summary>
    private sealed class CloneHook(Func<string, string, CancellationToken, Task<GitResult>> onClone) : IGitRunner
    {
        private readonly GitRunner _real = new();
        public int CloneCalls { get; private set; }

        public Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args, CancellationToken cancellationToken = default, TimeSpan? timeout = null)
        {
            if (args.Count > 0 && args[0] == "clone")
            {
                CloneCalls++;
                return onClone(workingDirectory, args[^1], cancellationToken);
            }

            return _real.RunAsync(workingDirectory, args, cancellationToken, timeout);
        }
    }

    /// <summary>Makes the half-finished folder a killed git leaves, with a read-only object file.</summary>
    private static void MakePartialClone(string parent, string folder)
    {
        var objects = Path.Combine(parent, folder, ".git", "objects", "pack");
        Directory.CreateDirectory(objects);
        var file = Path.Combine(objects, "tmp_pack_x");
        File.WriteAllText(file, "partial");
        File.SetAttributes(file, FileAttributes.ReadOnly);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "Timed out waiting.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Cancelling_a_running_clone_leaves_no_folder_and_shows_no_error()
    {
        var started = new TaskCompletionSource();
        var runner = new CloneHook(async (parent, folder, token) =>
        {
            MakePartialClone(parent, folder);
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return GitResult.Fail("unreachable");
        });
        var main = await StartAsync(SettingsWith(), new GitService(runner));
        _prompts.Clone = new CloneRequest("https://example.invalid/x.git", "fresh");
        Assert.False(main.IsCloning);
        Assert.False(main.CancelCloneCommand.CanExecute(null));

        var clone = main.CloneCommand.ExecuteAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(main.IsCloning);
        Assert.True(main.CancelCloneCommand.CanExecute(null));
        Assert.True(Directory.Exists(Path.Combine(Projects, "fresh")));

        await main.CancelCloneCommand.ExecuteAsync();
        await clone;

        Assert.False(Directory.Exists(Path.Combine(Projects, "fresh")));
        Assert.False(main.IsCloning);
        Assert.False(main.IsBusy);
        Assert.False(main.CancelCloneCommand.CanExecute(null));
        Assert.Equal("Clone cancelled. Nothing was left behind.", main.StatusText);
        Assert.Empty(_prompts.Errors);
        Assert.Empty(main.Repos);
        Assert.Empty(main.TrackedRepositories);
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_clone_and_removes_what_it_made()
    {
        var runner = new CloneHook((parent, folder, token) =>
        {
            MakePartialClone(parent, folder);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(GitResult.Fail("unreachable"));
        });
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        var (result, path) = await new GitService(runner).CloneAsync("https://example.invalid/x.git", Projects, "fresh", cancel.Token);

        Assert.False(result.Success);
        Assert.Contains("cancelled", result.Summary);
        Assert.Contains("Nothing was left behind", result.Summary);
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public async Task A_failed_clone_that_left_a_partial_folder_is_cleaned_up()
    {
        var runner = new CloneHook((parent, folder, _) =>
        {
            MakePartialClone(parent, folder);
            return Task.FromResult(new GitResult(128, string.Empty, "fatal: remote hung up"));
        });
        var main = await StartAsync(SettingsWith(), new GitService(runner));
        _prompts.Clone = new CloneRequest("https://example.invalid/x.git", "fresh");

        await main.CloneCommand.ExecuteAsync();

        Assert.False(Directory.Exists(Path.Combine(Projects, "fresh")));
        Assert.Contains("remote hung up", main.StatusText);
        Assert.Single(_prompts.Errors);
        Assert.Empty(main.Repos);

        // The same name works on the next try.
        _prompts.Errors.Clear();
        await main.CloneCommand.ExecuteAsync();
        Assert.Equal(2, runner.CloneCalls);
        Assert.Single(_prompts.Errors);
        Assert.DoesNotContain("already exists", _prompts.Errors[0]);
    }

    [Fact]
    public async Task A_folder_that_existed_before_is_never_touched_by_a_clone_or_its_clean_up()
    {
        var existing = Path.Combine(Projects, "copy");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "mine.txt"), "keep");
        var runner = new CloneHook((_, _, _) => Task.FromResult(GitResult.Fail("must not run")));

        var (result, _) = await new GitService(runner).CloneAsync("https://example.invalid/x.git", Projects, "copy");

        Assert.False(result.Success);
        Assert.Contains("already exists", result.Summary);
        Assert.Equal(0, runner.CloneCalls);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(existing, "mine.txt")));
    }

    [Fact]
    public async Task Clean_up_does_not_follow_a_junction_out_of_the_clone_folder()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var outside = Path.Combine(_sandbox.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "keep");
        var runner = new CloneHook((parent, folder, _) =>
        {
            MakePartialClone(parent, folder);
            var link = Path.Combine(parent, folder, "link");
            var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(link);
            psi.ArgumentList.Add(outside);
            using var process = Process.Start(psi)!;
            process.WaitForExit();
            Assert.True(Directory.Exists(link), "The test could not make a junction.");
            return Task.FromResult(GitResult.Fail("fatal: broken"));
        });

        var (result, path) = await new GitService(runner).CloneAsync("https://example.invalid/x.git", Projects, "fresh");

        Assert.False(result.Success);
        Assert.False(Directory.Exists(path));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "precious.txt")));
    }

    [Fact]
    public async Task When_the_clean_up_fails_the_result_says_so_instead_of_throwing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        FileStream? held = null;
        var runner = new CloneHook((parent, folder, _) =>
        {
            MakePartialClone(parent, folder);
            // An open file without sharing can't be deleted on Windows.
            held = new FileStream(Path.Combine(parent, folder, "locked.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            return Task.FromResult(new GitResult(128, string.Empty, "fatal: broken"));
        });

        try
        {
            var (result, path) = await new GitService(runner).CloneAsync("https://example.invalid/x.git", Projects, "fresh");

            Assert.False(result.Success);
            Assert.Contains("broken", result.Summary);
            Assert.Contains("couldn't be removed", result.Summary);
            Assert.Contains(path, result.Summary);
        }
        finally
        {
            held?.Dispose();
        }
    }

    // ---- Bug 19: bin and packages are ordinary folders ----

    [Fact]
    public void Both_scanners_find_repositories_under_bin_and_packages_folders()
    {
        var root = Path.Combine(_sandbox.Root, "work");
        var underPackages = Path.Combine(root, "packages", "lib");
        var underBin = Path.Combine(root, "bin", "tool");
        var skipped = Path.Combine(root, "node_modules", "dep");
        foreach (var repo in new[] { underPackages, underBin, skipped })
        {
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
        }

        var expected = new[] { underBin, underPackages }.Select(RepoPaths.Normalize).ToList();

        var fromDisk = DiskScanner.Scan([root]).Found;
        var fromFolder = RepoScanner.FindRepositories(root, maxDepth: 3).Select(RepoPaths.Normalize).ToList();

        Assert.Equal(expected, fromDisk.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(expected, fromFolder.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
    }
}
