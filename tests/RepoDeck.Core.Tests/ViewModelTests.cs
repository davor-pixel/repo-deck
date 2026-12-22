using RepoDeck.Core.GitHub;
using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

public sealed class ViewModelTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly FakePrompts _prompts = new();

    public void Dispose() => _sandbox.Dispose();

    // Commit and Push are off by default, so tests that use them switch them on.
    private static FeatureToggles CommitOn() => new(new AppSettings { ShowPush = true, ShowCommit = true });

    [Fact]
    public async Task Row_shows_branch_counts_and_switches_branch_when_picked()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        RunGit(a, "switch", "-c", "feature");
        CommitFile(a, "f.txt", "f", "Feature");
        RunGit(a, "push", "-u", "origin", "feature");
        RunGit(a, "switch", "main");
        WriteFile(a, "new.txt", "x");
        var row = new RepoRowViewModel(a, "a", _git, _prompts);

        await row.RefreshAsync();
        await row.LoadBranchesAsync();

        Assert.Equal("main", row.SelectedBranch?.DisplayName);
        Assert.Equal(new[] { "feature", "main" }, row.Branches.Select(b => b.DisplayName));
        Assert.Equal("0", row.BehindText);
        Assert.Equal("0", row.AheadText);
        Assert.Equal(1, row.ChangedFiles);
        Assert.Equal("origin/main", row.UpstreamText);

        row.SelectedBranch = row.Branches.Single(b => b.DisplayName == "feature");
        await row.CurrentOperation;

        Assert.False(row.IsError, row.Message);
        Assert.Equal("Switched to feature", row.Message);
        Assert.Equal("feature", (await _git.GetStatusAsync(a)).Branch);
        Assert.Equal("feature", row.SelectedBranch?.DisplayName);
    }

    [Fact]
    public async Task Failed_pull_shows_an_error_on_the_row()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var b = _sandbox.Clone("b");
        CommitFile(a, "a.txt", "a", "From A");
        RunGit(a, "push");
        CommitFile(b, "b.txt", "b", "From B");
        var row = new RepoRowViewModel(b, "b", _git, _prompts);
        await row.FetchAsync();
        Assert.Equal("1", row.BehindText);
        Assert.Equal("1", row.AheadText);

        await row.PullCommand.ExecuteAsync();

        Assert.True(row.IsError);
        Assert.Contains("can't be fast-forwarded", row.Message);
        Assert.False(row.IsBusy);
    }

    [Fact]
    public async Task Commit_asks_for_a_message_and_commits_everything()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        WriteFile(a, "y.txt", "y");
        var row = new RepoRowViewModel(a, "a", _git, _prompts, CommitOn());
        await row.RefreshAsync();
        Assert.True(row.CommitCommand.CanExecute(null));
        _prompts.CommitMessage = "Add x and y";

        await row.CommitCommand.ExecuteAsync();

        Assert.Equal(("a", 2), _prompts.LastCommitQuestion);
        Assert.Equal(
            [new ChangedFile(ChangeKind.New, "x.txt"), new ChangedFile(ChangeKind.New, "y.txt")],
            _prompts.LastCommitChanges);
        Assert.Equal("Committed", row.Message);
        Assert.Equal(0, row.ChangedFiles);
        Assert.Equal("1", row.AheadText);
        Assert.False(row.CommitCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancelled_commit_changes_nothing()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        var row = new RepoRowViewModel(a, "a", _git, _prompts, CommitOn());
        await row.RefreshAsync();
        var head = Head(a);
        _prompts.CommitMessage = null;

        await row.CommitCommand.ExecuteAsync();

        Assert.Equal(head, Head(a));
        Assert.Equal(1, row.ChangedFiles);
    }

    [Fact]
    public async Task Main_view_finds_repositories_and_fetches_all()
    {
        var projects = Path.Combine(_sandbox.Root, "projects");
        Directory.CreateDirectory(projects);
        var upstream = _sandbox.CloneWithFirstCommit("upstream");
        RunGit(projects, "clone", _sandbox.RemotePath, Path.Combine(projects, "one"));
        RunGit(projects, "clone", _sandbox.RemotePath, Path.Combine(projects, "two"));
        CommitFile(upstream, "n.txt", "n", "New");
        RunGit(upstream, "push");
        var settings = new AppSettings { RootFolder = projects, AutoFetch = true };
        var main = new MainViewModel(_git, _prompts, settings, settingsPath: null);

        await main.InitializeAsync();

        Assert.Equal(new[] { "one", "two" }, main.Repos.Select(r => r.Name));
        Assert.All(main.Repos, r => Assert.Equal("1", r.BehindText));
        Assert.StartsWith("Fetched 2", main.StatusText);
    }

    [Fact]
    public async Task Main_view_explains_a_missing_folder()
    {
        var settings = new AppSettings { RootFolder = Path.Combine(_sandbox.Root, "missing") };
        var main = new MainViewModel(_git, _prompts, settings, settingsPath: null);

        await main.InitializeAsync();

        Assert.Empty(main.Repos);
        Assert.Contains("doesn't exist", main.StatusText);
    }

    [Fact]
    public async Task First_start_with_a_default_folder_that_does_not_exist_is_empty_and_creates_nothing()
    {
        var settingsPath = Path.Combine(_sandbox.Root, "settings", "settings.json");
        var folder = Path.Combine(_sandbox.Root, "source", "repos");
        var settings = new AppSettings { RootFolder = folder };
        var main = new MainViewModel(_git, _prompts, settings, settingsPath);

        await main.InitializeAsync();

        Assert.Empty(main.Repos);
        Assert.False(Directory.Exists(folder));
        Assert.Contains(folder, main.StatusText);
        Assert.Contains("Clone", main.StatusText);
    }

    [Fact]
    public async Task Clone_adds_the_new_repository_as_a_row()
    {
        _sandbox.CloneWithFirstCommit("upstream");
        var projects = Path.Combine(_sandbox.Root, "projects");
        Directory.CreateDirectory(projects);
        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = projects, AutoFetch = false }, null);
        await main.InitializeAsync();
        Assert.Empty(main.Repos);
        _prompts.Clone = new CloneRequest(_sandbox.RemotePath, "fresh");

        await main.CloneCommand.ExecuteAsync();

        var row = Assert.Single(main.Repos);
        Assert.Equal("fresh", row.Name);
        Assert.Equal("Cloned", row.Message);
        Assert.Equal("main", row.SelectedBranch?.DisplayName);
        Assert.Empty(_prompts.Errors);
    }

    [Fact]
    public async Task Failed_clone_shows_an_error_and_adds_nothing()
    {
        var projects = Path.Combine(_sandbox.Root, "projects");
        Directory.CreateDirectory(projects);
        var main = new MainViewModel(_git, _prompts, new AppSettings { RootFolder = projects, AutoFetch = false }, null);
        _prompts.Clone = new CloneRequest(Path.Combine(_sandbox.Root, "missing.git"), "x");

        await main.CloneCommand.ExecuteAsync();

        Assert.Empty(main.Repos);
        Assert.Single(_prompts.Errors);
        Assert.StartsWith("Clone failed", main.StatusText);
    }

    internal sealed class FakePrompts : IUserPrompts
    {
        public bool DeleteAnswer { get; set; }
        public IReadOnlyList<string>? LastDeleteWarnings { get; private set; }

        public bool ConfirmDelete(string repoName, string repoPath, IReadOnlyList<string> warnings)
        {
            LastDeleteWarnings = warnings;
            return DeleteAnswer;
        }

        public string? CommitMessage { get; set; }
        public (string, int)? LastCommitQuestion { get; private set; }

        /// <summary>The list the commit dialog would have shown; null when it couldn't be read.</summary>
        public IReadOnlyList<ChangedFile>? LastCommitChanges { get; private set; }

        /// <summary>Runs while the commit dialog would be open.</summary>
        public Action? WhileAskingCommitMessage { get; set; }

        /// <summary>Runs while the "publish again?" question would be open.</summary>
        public Action? WhileAskingPublishAgain { get; set; }

        public string? AskCommitMessage(string repoName, int changedFiles, IReadOnlyList<ChangedFile>? changes)
        {
            WhileAskingCommitMessage?.Invoke();
            LastCommitQuestion = (repoName, changedFiles);
            LastCommitChanges = changes;
            return CommitMessage;
        }

        public CloneRequest? Clone { get; set; }
        public List<string> Errors { get; } = [];

        public GitHubListResult? GitHubList { get; private set; }

        /// <summary>How many more times the user presses Reload in the Clone window.</summary>
        public int CloneReloads { get; set; }

        public CloneRequest? AskCloneDetails(string cloneFolder, Func<bool, CancellationToken, Task<GitHubListResult>> loadGitHubRepos)
        {
            GitHubList = loadGitHubRepos(false, CancellationToken.None).GetAwaiter().GetResult();
            for (var i = 0; i < CloneReloads; i++)
            {
                GitHubList = loadGitHubRepos(true, CancellationToken.None).GetAwaiter().GetResult();
            }

            return Clone;
        }

        /// <summary>Runs the search and ticks every new repository, like a user pressing Search, Tick all new, Add.</summary>
        public bool FindTicksAll { get; set; } = true;
        public FindReposViewModel? LastSearch { get; private set; }

        public IReadOnlyList<string>? FindRepositories(FindReposViewModel search)
        {
            LastSearch = search;
            search.SearchAsync().GetAwaiter().GetResult();
            if (!FindTicksAll)
            {
                return null;
            }

            search.TickAllNew();
            return search.SelectedPaths;
        }

        public bool PublishAgainAnswer { get; set; }
        public (string Repo, string Branch, string Upstream)? LastPublishAgainQuestion { get; private set; }

        public bool ConfirmPublishAgain(string repoName, string branch, string goneUpstream)
        {
            WhileAskingPublishAgain?.Invoke();
            LastPublishAgainQuestion = (repoName, branch, goneUpstream);
            return PublishAgainAnswer;
        }

        public void ShowError(string message) => Errors.Add(message);

        public string? FolderToPick { get; set; }

        /// <summary>Runs while the folder picker would be open.</summary>
        public Action? WhilePickingFolder { get; set; }

        public string? PickFolder(string currentFolder, string title)
        {
            WhilePickingFolder?.Invoke();
            return FolderToPick;
        }

        public string? GroupAnswer { get; set; }
        public (string Title, string Current, IReadOnlyList<string> Existing, bool OfferUngrouped)? LastGroupQuestion { get; private set; }

        public string? AskGroupName(string title, string current, IReadOnlyList<string> existingGroups, bool offerUngrouped)
        {
            LastGroupQuestion = (title, current, existingGroups, offerUngrouped);
            return GroupAnswer;
        }
    }
}
