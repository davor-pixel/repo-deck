using RepoDeck.Core.Deleting;
using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>Moves folders into a trash folder instead of the Windows Recycle Bin.</summary>
internal sealed class FakeRecycler(string trash) : IFolderRecycler
{
    public List<string> Recycled { get; } = [];
    public bool Cancel { get; set; }

    public bool Recycle(string fullPath)
    {
        if (Cancel) return false;
        Directory.CreateDirectory(trash);
        Directory.Move(fullPath, Path.Combine(trash, Guid.NewGuid().ToString("N")));
        Recycled.Add(fullPath);
        return true;
    }
}

public sealed class DeleteTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());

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

    [Theory]
    [InlineData("/r/projects", "/r/projects/a", true)]
    [InlineData("/r/projects/", "/r/projects/a/b", true)]
    [InlineData("/r/projects", "/r/projects", false)]
    [InlineData("/r/projects", "/r/projects/", false)]
    [InlineData("/r/projects", "/r/projects2/a", false)]
    [InlineData("/r/projects", "/r/projects/../other", false)]
    [InlineData("/r/projects", "/r", false)]
    [InlineData("", "/r/a", false)]
    public void Path_guard_only_allows_folders_below_the_root(string root, string path, bool inside)
    {
        root = root.Replace('/', Path.DirectorySeparatorChar);
        path = path.Replace('/', Path.DirectorySeparatorChar);
        if (OperatingSystem.IsWindows())
        {
            root = root.Length > 0 ? "C:" + root : root;
            path = "C:" + path;
        }

        Assert.Equal(inside, PathGuard.IsStrictlyInside(root, path));
    }

    [Fact]
    public void Protected_folders_are_drive_roots_user_and_system_folders_and_their_parents()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.True(PathGuard.IsProtected(Path.GetPathRoot(_sandbox.Root)!));
        Assert.True(PathGuard.IsProtected(home));
        Assert.True(PathGuard.IsProtected(Path.GetDirectoryName(home)!));
        Assert.True(PathGuard.IsProtected(""));
        Assert.False(PathGuard.IsProtected(Path.Combine(home, "code", "my-repo")));
        Assert.False(PathGuard.IsProtected(_sandbox.Root));
    }

    [Fact]
    public async Task Clean_pushed_repository_has_no_warnings()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("clean");

        Assert.Empty(await _git.GetDeleteWarningsAsync(repo));
    }

    [Fact]
    public async Task Warns_about_uncommitted_files_unpushed_commits_on_any_branch_and_stashes()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("busy");
        RunGit(repo, "switch", "-c", "side");
        CommitFile(repo, "side.txt", "s", "Side work");
        RunGit(repo, "switch", "main");
        WriteFile(repo, "README.md", "stash me\n");
        RunGit(repo, "stash");
        WriteFile(repo, "loose.txt", "x");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("1 uncommitted change"));
        Assert.Contains(warnings, w => w.Contains("1 commit on local branches"));
        Assert.Contains(warnings, w => w.Contains("1 stash"));
    }

    [Fact]
    public async Task Warns_when_there_is_no_remote()
    {
        Directory.CreateDirectory(Projects);
        var repo = Path.Combine(Projects, "solo");
        RunGit(Projects, "init", "-b", "main", repo);
        Configure(repo);
        CommitFile(repo, "a.txt", "a", "A");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        Assert.Contains(warnings, w => w.Contains("no remote"));
    }

    [Fact]
    public void Remover_refuses_untracked_folders_drive_roots_and_non_repositories()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var inside = CloneIntoProjects("inside");
        var outside = _sandbox.Clone("outside");
        var notRepo = Path.Combine(Projects, "plain");
        Directory.CreateDirectory(notRepo);
        var recycler = new FakeRecycler(Path.Combine(_sandbox.Root, "trash"));
        var remover = new RepoRemover(() => [inside, outside, notRepo], recycler);

        Assert.False(new RepoRemover(() => [inside], recycler).Remove(outside).Success);
        Assert.False(remover.Remove(Path.GetPathRoot(inside)!).Success);
        Assert.False(remover.Remove(notRepo).Success);
        Assert.Empty(recycler.Recycled);
        Assert.True(Directory.Exists(outside));

        var ok = remover.Remove(inside);

        Assert.True(ok.Success, ok.Summary);
        Assert.False(Directory.Exists(inside));
        Assert.Equal(_sandbox.RemoteHead(), RunGit(_sandbox.RemotePath, "rev-parse", "main").Trim());
    }

    [Fact]
    public void Cancelled_recycle_reports_that_nothing_was_removed()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("keep");
        var remover = new RepoRemover(() => [repo], new FakeRecycler(Path.Combine(_sandbox.Root, "trash")) { Cancel = true });

        var result = remover.Remove(repo);

        Assert.False(result.Success);
        Assert.True(Directory.Exists(repo));
    }

    [Fact]
    public async Task Delete_button_is_off_by_default_and_needs_a_yes()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var repo = CloneIntoProjects("target");
        WriteFile(repo, "unsaved.txt", "x");
        var prompts = new ViewModelTests.FakePrompts();
        var recycler = new FakeRecycler(Path.Combine(_sandbox.Root, "trash"));
        var settings = new AppSettings { RootFolder = Projects, AutoFetch = false };
        var main = new MainViewModel(_git, prompts, settings, null, recycler);
        await main.InitializeAsync();
        var row = Assert.Single(main.Repos);

        Assert.False(row.DeleteCommand.CanExecute(null));

        main.Features.ShowDelete = true;
        Assert.True(row.DeleteCommand.CanExecute(null));

        prompts.DeleteAnswer = false;
        await row.DeleteCommand.ExecuteAsync();
        Assert.True(Directory.Exists(repo));
        Assert.Single(main.Repos);
        Assert.Contains(prompts.LastDeleteWarnings!, w => w.Contains("uncommitted"));

        prompts.DeleteAnswer = true;
        await row.DeleteCommand.ExecuteAsync();
        Assert.False(Directory.Exists(repo));
        Assert.Empty(main.Repos);
        Assert.Contains("Nothing was changed on GitHub", main.StatusText);
        Assert.Empty(main.TrackedRepositories);
        Assert.Equal(_sandbox.RemoteHead(), RunGit(_sandbox.RemotePath, "rev-parse", "HEAD").Trim());
    }
}
