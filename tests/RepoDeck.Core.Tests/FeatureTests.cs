using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.Tools;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

public sealed class FeatureTests : IDisposable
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

    [Fact]
    public void Settings_defaults_keep_push_commit_and_delete_off()
    {
        var s = new AppSettings();

        Assert.False(s.ShowPush);
        Assert.False(s.ShowCommit);
        Assert.True(s.ShowClone);
        Assert.True(s.ShowPullAll);
        Assert.False(s.ShowDelete);
        Assert.True(s.AutoFetch);
        Assert.Equal(10, s.AutoFetchMinutes);
    }

    [Fact]
    public void A_new_install_has_push_and_commit_off_and_a_saved_true_is_kept()
    {
        var path = Path.Combine(_sandbox.Root, "settings", "settings.json");

        // No file yet: both are off, and so are the buttons.
        var fresh = AppSettings.Load(path);
        Assert.False(fresh.ShowPush);
        Assert.False(fresh.ShowCommit);
        var features = new FeatureToggles(fresh);
        Assert.False(features.ShowPush);
        Assert.False(features.ShowCommit);

        // Saving what a user switched on writes it, and the next start reads it back as on.
        var saved = new AppSettings { ShowPush = true, ShowCommit = true };
        saved.Save(path);
        Assert.Contains("\"ShowPush\": true", File.ReadAllText(path));
        var reloaded = AppSettings.Load(path);
        Assert.True(reloaded.ShowPush);
        Assert.True(reloaded.ShowCommit);

        // A file written by an older version, where both were on by default, is read as it is.
        File.WriteAllText(path, """{ "ShowPush": true, "ShowCommit": true, "ShowClone": false }""");
        var old = AppSettings.Load(path);
        Assert.True(old.ShowPush);
        Assert.True(old.ShowCommit);
        Assert.False(old.ShowClone);

        // Only one of them saved on: the other one stays off.
        File.WriteAllText(path, """{ "ShowCommit": true }""");
        var one = AppSettings.Load(path);
        Assert.False(one.ShowPush);
        Assert.True(one.ShowCommit);
    }

    [Fact]
    public async Task Turning_switches_off_saves_them_and_disables_the_buttons()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("one");
        WriteFile(repo, "x.txt", "x");
        var settingsPath = Path.Combine(_sandbox.Root, "settings", "settings.json");
        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = Projects, AutoFetch = false, ShowPush = true, ShowCommit = true }, settingsPath);
        await main.InitializeAsync();
        var row = Assert.Single(main.Repos);
        Assert.True(row.PushCommand.CanExecute(null));
        Assert.True(row.CommitCommand.CanExecute(null));

        main.Features.ShowPush = false;
        main.Features.ShowCommit = false;
        main.Features.ShowClone = false;
        main.Features.AutoFetchMinutes = 30;

        Assert.False(row.PushCommand.CanExecute(null));
        Assert.False(row.CommitCommand.CanExecute(null));
        Assert.True(row.PullCommand.CanExecute(null));
        Assert.False(main.CloneCommand.CanExecute(null));
        var saved = AppSettings.Load(settingsPath);
        Assert.False(saved.ShowPush);
        Assert.False(saved.ShowCommit);
        Assert.False(saved.ShowClone);
        Assert.Equal(30, saved.AutoFetchMinutes);
        Assert.Equal("Fetch every 30 minutes", main.Features.AutoFetchText);
    }

    [Fact]
    public async Task Pull_all_pulls_only_safe_repositories_and_says_why_it_skipped_the_rest()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        var clean = CloneIntoProjects("a-clean");
        var dirty = CloneIntoProjects("b-dirty");
        var ahead = CloneIntoProjects("c-ahead");
        var current = CloneIntoProjects("d-current");
        CommitFile(upstream, "new.txt", "n", "New upstream commit");
        RunGit(upstream, "push");
        RunGit(current, "pull");
        WriteFile(dirty, "wip.txt", "wip");
        CommitFile(ahead, "mine.txt", "m", "Local commit");
        var dirtyHead = Head(dirty);
        var aheadHead = Head(ahead);
        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = Projects, AutoFetch = false }, null);
        await main.InitializeAsync();

        await main.PullAllCommand.ExecuteAsync();

        Assert.Equal(Head(upstream), Head(clean));
        Assert.Equal(dirtyHead, Head(dirty));
        Assert.Equal(aheadHead, Head(ahead));
        var rows = main.Repos.ToDictionary(r => r.Name);
        Assert.Equal("Pulled", rows["a-clean"].Message);
        Assert.Contains("uncommitted", rows["b-dirty"].Message);
        Assert.Contains("local commits", rows["c-ahead"].Message);
        Assert.False(rows["b-dirty"].IsError);
        Assert.Equal(string.Empty, rows["d-current"].Message);
        Assert.StartsWith("Pulled 1, skipped 2", main.StatusText);
    }

    [Fact]
    public async Task Auto_fetch_runs_only_when_switched_on()
    {
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        CloneIntoProjects("one");
        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = Projects, AutoFetch = false }, null);
        await main.InitializeAsync();
        CommitFile(upstream, "n.txt", "n", "New");
        RunGit(upstream, "push");

        await main.AutoFetchTickAsync();
        Assert.Equal("0", main.Repos[0].BehindText);

        main.Features.AutoFetch = true;
        await main.AutoFetchTickAsync();
        Assert.Equal("1", main.Repos[0].BehindText);
    }

    [Fact]
    public void Tool_finder_looks_through_path_folders_in_order()
    {
        var first = Path.Combine(_sandbox.Root, "bin1");
        var second = Path.Combine(_sandbox.Root, "bin2");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(second, "code.cmd"), "");
        File.WriteAllText(Path.Combine(first, "wt.exe"), "");
        var path = string.Join(Path.PathSeparator, first, "", second);

        Assert.Equal(Path.Combine(second, "code.cmd"), ToolFinder.FindOnPath("code", [".cmd", ".exe"], path));
        Assert.Equal(Path.Combine(first, "wt.exe"), ToolFinder.FindOnPath("wt", [".exe"], path));
        Assert.Null(ToolFinder.FindOnPath("missing", [".exe"], path));
    }
}
