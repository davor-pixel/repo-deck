using RepoDeck.Core.Git;
using RepoDeck.Core.GitHub;
using RepoDeck.Core.Scanning;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>The saved list of repositories: first start, Add folder, Find repos, Remove from list.</summary>
public sealed class RepoListTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public RepoListTests() => _sandbox.CloneWithFirstCommit("upstream");

    public void Dispose() => _sandbox.Dispose();

    private string Projects => Path.Combine(_sandbox.Root, "projects");
    private string Elsewhere => Path.Combine(_sandbox.Root, "elsewhere");
    private string SettingsPath => Path.Combine(_sandbox.Root, "settings", "settings.json");

    private string CloneInto(string parent, string name)
    {
        Directory.CreateDirectory(parent);
        var path = Path.Combine(parent, name);
        RunGit(parent, "clone", _sandbox.RemotePath, path);
        Configure(path);
        return path;
    }

    private MainViewModel NewMain(AppSettings? settings = null) =>
        new(_git, _prompts, settings ?? AppSettings.Load(SettingsPath), SettingsPath, searchRoots: () => [Projects, Elsewhere]);

    [Fact]
    public async Task First_start_fills_the_list_from_the_clone_folder_and_later_starts_keep_it()
    {
        CloneInto(Projects, "one");
        var main = NewMain(new AppSettings { RootFolder = Projects, AutoFetch = false });
        await main.InitializeAsync();
        Assert.Equal(["one"], main.Repos.Select(r => r.Name));
        Assert.Single(AppSettings.Load(SettingsPath).Repositories!);

        CloneInto(Projects, "two");
        var again = NewMain();
        await again.InitializeAsync();

        Assert.Equal(["one"], again.Repos.Select(r => r.Name));
    }

    [Fact]
    public async Task Add_folder_adds_the_repository_that_holds_the_picked_folder()
    {
        var repo = CloneInto(Elsewhere, "side-project");
        Directory.CreateDirectory(Path.Combine(repo, "src", "deep"));
        var main = NewMain(new AppSettings { RootFolder = Projects, AutoFetch = false, Repositories = [] });
        await main.InitializeAsync();
        _prompts.FolderToPick = Path.Combine(repo, "src", "deep");

        await main.AddFolderCommand.ExecuteAsync();

        var row = Assert.Single(main.Repos);
        Assert.Equal("side-project", row.Name);
        Assert.True(RepoPaths.Same(repo, row.Path));
        Assert.Equal("main", row.SelectedBranch?.DisplayName);
        Assert.Single(AppSettings.Load(SettingsPath).Repositories!);

        await main.AddFolderCommand.ExecuteAsync();
        Assert.Single(main.Repos);
        Assert.Contains("already in your list", main.StatusText);
    }

    [Fact]
    public async Task Add_folder_rejects_a_folder_that_is_not_a_repository()
    {
        var plain = Path.Combine(_sandbox.Root, "plain");
        Directory.CreateDirectory(plain);
        var main = NewMain(new AppSettings { RootFolder = Projects, AutoFetch = false, Repositories = [] });
        await main.InitializeAsync();
        _prompts.FolderToPick = plain;

        await main.AddFolderCommand.ExecuteAsync();

        Assert.Empty(main.Repos);
        var error = Assert.Single(_prompts.Errors);
        Assert.Contains("isn't a Git repository", error);
    }

    [Fact]
    public async Task Remove_from_list_drops_the_row_and_leaves_the_folder()
    {
        var repo = CloneInto(Projects, "keep-me");
        var main = NewMain(new AppSettings { RootFolder = Projects, AutoFetch = false });
        await main.InitializeAsync();
        var row = Assert.Single(main.Repos);

        await row.RemoveFromListCommand.ExecuteAsync();

        Assert.Empty(main.Repos);
        Assert.True(Directory.Exists(repo));
        Assert.Empty(AppSettings.Load(SettingsPath).Repositories!);
        Assert.Contains("The folder is still at", main.StatusText);
    }

    [Fact]
    public async Task A_missing_folder_shows_a_clear_message_instead_of_failing()
    {
        var main = NewMain(new AppSettings
        {
            RootFolder = Projects, AutoFetch = false, Repositories = [Path.Combine(_sandbox.Root, "gone")],
        });

        await main.InitializeAsync();
        await main.Repos[0].FetchAsync();

        var row = Assert.Single(main.Repos);
        Assert.True(row.IsError);
        Assert.Contains("no longer exists", row.Message);
        Assert.Contains("1 with a problem", main.StatusText);
    }

    [Fact]
    public async Task Find_repos_marks_ones_already_listed_and_adds_only_ticked_ones()
    {
        var tracked = CloneInto(Projects, "tracked");
        CloneInto(Elsewhere, "found-a");
        CloneInto(Path.Combine(Elsewhere, "deeper", "still"), "found-b");
        CloneInto(Path.Combine(Elsewhere, "node_modules"), "ignored");
        var main = NewMain(new AppSettings { RootFolder = Projects, AutoFetch = false, Repositories = [tracked] });
        await main.InitializeAsync();

        _prompts.FindTicksAll = false;
        await main.FindReposCommand.ExecuteAsync();
        var search = _prompts.LastSearch!;
        Assert.Equal(3, search.Results.Count);
        Assert.Single(search.Results, r => r.IsTracked);
        Assert.Empty(search.SelectedPaths);
        Assert.Single(main.Repos);

        _prompts.FindTicksAll = true;
        await main.FindReposCommand.ExecuteAsync();

        Assert.Equal(["found-a", "found-b", "tracked"], main.Repos.Select(r => r.Name));
        Assert.Equal("Added 2 repositories", main.StatusText);
    }

    [Fact]
    public async Task Find_repos_can_be_stopped()
    {
        var search = new FindReposViewModel(["/anywhere"], [], (roots, progress, ct) =>
        {
            ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            return new DiskScanResult(["/anywhere/repo"], 42, ct.IsCancellationRequested);
        });

        var running = search.SearchAsync();
        while (!search.IsScanning)
        {
            await Task.Delay(10);
        }

        Assert.True(search.StopCommand.CanExecute(null));
        search.Stop();
        await running;

        Assert.False(search.IsScanning);
        Assert.StartsWith("Stopped after 42 folders", search.ProgressText);
        Assert.Single(search.Results);
    }

    [Fact]
    public void Disk_scanner_skips_dependency_and_hidden_folders_and_does_not_look_inside_repositories()
    {
        var a = CloneInto(Elsewhere, "a");
        CloneInto(Path.Combine(a, "vendor"), "inner");
        CloneInto(Path.Combine(Elsewhere, ".cache"), "hidden");
        CloneInto(Path.Combine(Elsewhere, "AppData"), "app");
        CloneInto(Path.Combine(Elsewhere, "obj"), "build");
        CloneInto(Path.Combine(Elsewhere, "venv"), "python");
        CloneInto(Path.Combine(Elsewhere, "node_modules"), "js");
        var b = CloneInto(Path.Combine(Elsewhere, "x", "y", "z"), "b");

        var result = DiskScanner.Scan([Elsewhere]);

        Assert.False(result.Cancelled);
        Assert.Equal([RepoPaths.Normalize(a), RepoPaths.Normalize(b)], result.Found);
    }

    [Fact]
    public void Display_names_use_the_path_below_the_clone_folder_and_tell_twins_apart()
    {
        var root = Path.Combine(_sandbox.Root, "p");
        var names = RepoPaths.DisplayNames(root,
        [
            Path.Combine(root, "web"),
            Path.Combine(root, "tools", "cli"),
            Path.Combine(_sandbox.Root, "work", "api"),
            Path.Combine(_sandbox.Root, "home", "api"),
        ]);

        Assert.Equal("web", names[Path.Combine(root, "web")]);
        Assert.Equal(Path.Combine("tools", "cli"), names[Path.Combine(root, "tools", "cli")]);
        Assert.Equal("api (work)", names[Path.Combine(_sandbox.Root, "work", "api")]);
        Assert.Equal("api (home)", names[Path.Combine(_sandbox.Root, "home", "api")]);
    }

    [Fact]
    public async Task Clone_window_lists_github_repositories_through_the_cli()
    {
        var json = """
            {"full_name":"me/old","clone_url":"https://github.com/me/old.git","ssh_url":"git@github.com:me/old.git","private":false,"description":"","pushed_at":"2025-01-01T00:00:00Z"}
            {"full_name":"me/new","clone_url":"https://github.com/me/new.git","ssh_url":"git@github.com:me/new.git","private":true,"description":"Fresh","pushed_at":"2026-12-01T00:00:00Z"}
            """;
        var gh = new GitHubCli(new CannedRunner(new GitResult(0, json, string.Empty)));
        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = Projects, Repositories = [] }, null, gitHub: gh);

        await main.CloneCommand.ExecuteAsync();

        var list = _prompts.GitHubList!;
        Assert.Null(list.Problem);
        Assert.Equal(["me/new", "me/old"], list.Repositories.Select(r => r.NameWithOwner));
        Assert.Equal("me/new  (private)", list.Repositories[0].Label);
        Assert.Null(list.Repositories[1].Description);
    }

    [Fact]
    public async Task Clone_window_explains_a_missing_or_signed_out_github_cli()
    {
        var missing = new GitHubCli(new GitRunner("repodeck-no-such-program", notFoundMessage: GitHubCli.NotInstalledMessage));
        var signedOut = new GitHubCli(new CannedRunner(new GitResult(4, string.Empty,
            "To get started with GitHub CLI, please run:  gh auth login")));

        Assert.Equal(GitHubCli.NotInstalledMessage, (await missing.ListRepositoriesAsync()).Problem);
        Assert.Equal(GitHubCli.SignInMessage, (await signedOut.ListRepositoriesAsync()).Problem);

        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = Projects, Repositories = [] }, null);
        await main.CloneCommand.ExecuteAsync();
        Assert.Equal(GitHubCli.NotInstalledMessage, _prompts.GitHubList!.Problem);
    }

    [Fact]
    public async Task Cloning_adds_the_new_repository_to_the_saved_list()
    {
        var main = NewMain(new AppSettings { RootFolder = Projects, AutoFetch = false, Repositories = [] });
        await main.InitializeAsync();
        _prompts.Clone = new CloneRequest(_sandbox.RemotePath, "fresh");

        await main.CloneCommand.ExecuteAsync();

        Assert.Equal("Cloned", Assert.Single(main.Repos).Message);
        var saved = Assert.Single(AppSettings.Load(SettingsPath).Repositories!);
        Assert.True(RepoPaths.Same(Path.Combine(Projects, "fresh"), saved));
    }

    private sealed class CannedRunner(GitResult result) : IGitRunner
    {
        public Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null) => Task.FromResult(result);
    }
}
