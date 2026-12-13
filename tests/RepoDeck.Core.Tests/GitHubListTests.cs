using RepoDeck.Core.Git;
using RepoDeck.Core.GitHub;

namespace RepoDeck.Core.Tests;

/// <summary>The GitHub list in the Clone window: what is asked of gh, how the answer is read, and the in-memory cache.</summary>
public sealed class GitHubListTests
{
    private const string TwoPages = """
        {"full_name":"me/older","clone_url":"https://github.com/me/older.git","ssh_url":"git@github.com:me/older.git","private":true,"description":null,"pushed_at":"2025-03-01T10:00:00Z"}

        {"full_name":"acme/widgets","clone_url":"https://github.com/acme/widgets.git","ssh_url":"git@github.com:acme/widgets.git","private":false,"description":"Org repo","pushed_at":"2026-11-30T08:00:00Z"}
        {"full_name":"me/never-pushed","clone_url":"https://github.com/me/never-pushed.git","ssh_url":"git@github.com:me/never-pushed.git","private":false,"description":"","pushed_at":null}

        """;

    [Fact]
    public async Task Asks_gh_for_every_reachable_repository_with_separate_arguments()
    {
        var gh = new FakeGh { List = new GitResult(0, TwoPages, string.Empty), Protocol = new GitResult(0, "https\n", string.Empty) };

        await new GitHubCli(gh).ListRepositoriesAsync();

        var list = Assert.Single(gh.Calls, c => c[0] == "api");
        Assert.Equal(
            ["api", "--paginate", "user/repos?per_page=100&sort=pushed&affiliation=owner,collaborator,organization_member",
             "--jq", ".[] | {full_name, clone_url, ssh_url, private, description, pushed_at}"],
            list);
        Assert.Contains(gh.Calls, c => c.SequenceEqual(["config", "get", "git_protocol", "--host", "github.com"]));
        Assert.Equal(2, gh.Calls.Count);
    }

    [Fact]
    public async Task Reads_one_object_per_line_skipping_blank_lines_and_sorts_newest_push_first()
    {
        var gh = new FakeGh { List = new GitResult(0, TwoPages, string.Empty) };

        var result = await new GitHubCli(gh).ListRepositoriesAsync();

        Assert.Null(result.Problem);
        Assert.NotNull(result.LoadedAt);
        Assert.Equal(["acme/widgets", "me/older", "me/never-pushed"], result.Repositories.Select(r => r.NameWithOwner));

        var org = result.Repositories[0];
        Assert.Equal("acme", org.Owner);
        Assert.Equal("widgets", org.Name);
        Assert.False(org.IsPrivate);
        Assert.Equal("Org repo", org.Description);
        Assert.Equal("https://github.com/acme/widgets.git", org.Url);

        var priv = result.Repositories[1];
        Assert.True(priv.IsPrivate);
        Assert.Null(priv.Description);
        Assert.Equal("me/older  (private)", priv.Label);

        Assert.Null(result.Repositories[2].Description);
        Assert.Null(result.Repositories[2].PushedAt);
    }

    [Fact]
    public async Task Clones_over_https_unless_gh_is_set_to_ssh()
    {
        var https = await new GitHubCli(new FakeGh { List = new GitResult(0, TwoPages, string.Empty), Protocol = new GitResult(0, "https\n", string.Empty) })
            .ListRepositoriesAsync();
        var ssh = await new GitHubCli(new FakeGh { List = new GitResult(0, TwoPages, string.Empty), Protocol = new GitResult(0, "ssh\r\n", string.Empty) })
            .ListRepositoriesAsync();

        Assert.All(https.Repositories, r => Assert.StartsWith("https://github.com/", r.Url));
        Assert.All(ssh.Repositories, r => Assert.StartsWith("git@github.com:", r.Url));
    }

    [Theory]
    [InlineData(1, "", "")]
    [InlineData(0, "", "")]
    [InlineData(0, "something else", "")]
    [InlineData(1, "ssh", "gh: not found")]
    public async Task Falls_back_to_https_when_the_protocol_call_fails_or_is_odd(int exitCode, string output, string error)
    {
        var gh = new FakeGh { List = new GitResult(0, TwoPages, string.Empty), Protocol = new GitResult(exitCode, output, error) };

        var result = await new GitHubCli(gh).ListRepositoriesAsync();

        Assert.Null(result.Problem);
        Assert.All(result.Repositories, r => Assert.StartsWith("https://github.com/", r.Url));
    }

    [Fact]
    public async Task Explains_a_missing_or_signed_out_cli_on_the_new_call()
    {
        var missing = new GitHubCli(new GitRunner("repodeck-no-such-program", notFoundMessage: GitHubCli.NotInstalledMessage));
        var signedOut = new GitHubCli(new FakeGh { List = new GitResult(4, string.Empty, "To get started with GitHub CLI, please run:  gh auth login") });

        var a = await missing.ListRepositoriesAsync();
        var b = await signedOut.ListRepositoriesAsync();

        Assert.Equal(GitHubCli.NotInstalledMessage, a.Problem);
        Assert.Empty(a.Repositories);
        Assert.Equal(GitHubCli.SignInMessage, b.Problem);
    }

    [Fact]
    public async Task A_failing_later_page_fails_the_whole_call_instead_of_showing_a_half_list()
    {
        // gh prints the pages it got, then exits with an error.
        var gh = new FakeGh { List = new GitResult(1, TwoPages, "gh: HTTP 502") };

        var result = await new GitHubCli(gh).ListRepositoriesAsync();

        Assert.NotNull(result.Problem);
        Assert.Empty(result.Repositories);
    }

    [Fact]
    public async Task Unreadable_output_gives_a_problem_and_no_list()
    {
        var gh = new FakeGh { List = new GitResult(0, "{\"full_name\":\"me/ok\",\"clone_url\":\"x\"}\nthis is not json\n", string.Empty) };

        var result = await new GitHubCli(gh).ListRepositoriesAsync();

        Assert.Contains("couldn't read", result.Problem);
        Assert.Empty(result.Repositories);
    }

    [Theory]
    [InlineData("https://github.com/acme/widgets.git", "widgets")]
    [InlineData("git@github.com:acme/widgets.git", "widgets")]
    public void Folder_name_suggestion_works_for_both_kinds_of_address(string url, string expected) =>
        Assert.Equal(expected, CloneTarget.FolderNameFromUrl(url));

    [Fact]
    public async Task Second_load_uses_the_list_in_memory_and_a_forced_reload_asks_again()
    {
        var calls = 0;
        var cache = new GitHubRepoCache(_ => Task.FromResult(Result(++calls)));

        var first = await cache.GetAsync(false);
        var second = await cache.GetAsync(false);
        Assert.Equal(1, calls);
        Assert.Same(first, second);

        var reloaded = await cache.GetAsync(true);
        Assert.Equal(2, calls);
        Assert.Equal("repo2", reloaded.Repositories[0].Name);
        Assert.Equal("repo2", (await cache.GetAsync(false)).Repositories[0].Name);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_failed_first_load_is_not_cached()
    {
        var calls = 0;
        var cache = new GitHubRepoCache(_ => Task.FromResult(++calls == 1 ? new GitHubListResult([], "no network") : Result(calls)));

        var failed = await cache.GetAsync(false);
        Assert.Equal("no network", failed.Problem);

        var retried = await cache.GetAsync(false);
        Assert.Null(retried.Problem);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_failed_reload_keeps_the_old_list_and_shows_the_problem()
    {
        var calls = 0;
        var cache = new GitHubRepoCache(_ => Task.FromResult(++calls == 2 ? new GitHubListResult([], "no network") : Result(calls)));

        var first = await cache.GetAsync(false);
        var failed = await cache.GetAsync(true);

        Assert.Equal("no network", failed.Problem);
        Assert.Equal(first.Repositories, failed.Repositories);
        Assert.Equal(first.LoadedAt, failed.LoadedAt);

        // The old list is still what a plain open shows, without the problem.
        var again = await cache.GetAsync(false);
        Assert.Null(again.Problem);
        Assert.Equal(first.Repositories, again.Repositories);
        Assert.Equal(2, calls);
    }

    private static GitHubListResult Result(int n) =>
        new([new GitHubRepo($"me/repo{n}", $"https://github.com/me/repo{n}.git", false, null, null)], null) { LoadedAt = DateTimeOffset.Now };

    private sealed class FakeGh : IGitRunner
    {
        public GitResult List { get; set; } = new(0, string.Empty, string.Empty);
        public GitResult Protocol { get; set; } = GitResult.Fail("not set");
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null)
        {
            Calls.Add(args);
            return Task.FromResult(args[0] == "config" ? Protocol : List);
        }
    }
}
