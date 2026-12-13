using RepoDeck.Core.Git;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

public sealed class CloneTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());

    public void Dispose() => _sandbox.Dispose();

    [Theory]
    [InlineData("https://github.com/example/repo-deck.git", "repo-deck")]
    [InlineData("https://github.com/example/repo-deck", "repo-deck")]
    [InlineData("https://github.com/example/repo-deck/", "repo-deck")]
    [InlineData("  https://github.com/example/repo-deck.git  ", "repo-deck")]
    [InlineData("git@github.com:example/repo-deck.git", "repo-deck")]
    [InlineData("ssh://git@github.com/example/repo-deck.git", "repo-deck")]
    [InlineData("https://dev.azure.com/org/project/_git/Freight.Api", "Freight.Api")]
    [InlineData(@"C:\Repos\shared.git", "shared")]
    [InlineData("git@host:simple", "simple")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Folder_name_comes_from_the_address(string url, string expected)
    {
        Assert.Equal(expected, CloneTarget.FolderNameFromUrl(url));
    }

    [Theory]
    [InlineData("repo-deck", true)]
    [InlineData("My Repo", true)]
    [InlineData("a/b", false)]
    [InlineData(@"a\b", false)]
    [InlineData("..", false)]
    [InlineData("bad:name", false)]
    [InlineData("trailing.", false)]
    [InlineData("", false)]
    public void Folder_name_check(string name, bool valid)
    {
        Assert.Equal(valid, CloneTarget.IsValidFolderName(name));
    }

    [Fact]
    public async Task Clones_into_a_new_folder_under_the_root()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        var projects = Path.Combine(_sandbox.Root, "projects");

        var (result, path) = await _git.CloneAsync(_sandbox.RemotePath, projects, "copy");

        Assert.True(result.Success, result.Summary);
        Assert.Equal(Path.Combine(projects, "copy"), path);
        Assert.Equal(Head(a), Head(path));
        var status = await _git.GetStatusAsync(path);
        Assert.Equal("main", status.Branch);
        Assert.Equal("origin/main", status.Upstream);
    }

    [Fact]
    public async Task Refuses_when_the_folder_already_exists_and_leaves_it_alone()
    {
        _sandbox.CloneWithFirstCommit("a");
        var projects = Path.Combine(_sandbox.Root, "projects");
        var existing = Path.Combine(projects, "copy");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "mine.txt"), "keep");

        var (result, _) = await _git.CloneAsync(_sandbox.RemotePath, projects, "copy");

        Assert.False(result.Success);
        Assert.Contains("already exists", result.Summary);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(existing, "mine.txt")));
    }

    [Fact]
    public async Task Bad_address_gives_a_readable_error()
    {
        var projects = Path.Combine(_sandbox.Root, "projects");

        var (result, _) = await _git.CloneAsync(Path.Combine(_sandbox.Root, "no-such-repo.git"), projects, "nope");

        Assert.False(result.Success);
        Assert.Contains("fatal:", result.Summary);
        Assert.False(Directory.Exists(Path.Combine(projects, "nope")));
    }

    [Fact]
    public async Task Address_starting_with_a_dash_is_not_read_as_an_option()
    {
        var projects = Path.Combine(_sandbox.Root, "projects");

        var (result, _) = await _git.CloneAsync("--upload-pack=touch hacked", projects, "x");

        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(projects, "hacked")));
    }

    [Theory]
    [InlineData("", "name", "Paste the address")]
    [InlineData("https://example.invalid/r.git", "a/b", "can't be used")]
    public async Task Checks_input_before_running_git(string url, string folder, string expected)
    {
        var (result, _) = await _git.CloneAsync(url, _sandbox.Root, folder);

        Assert.False(result.Success);
        Assert.Contains(expected, result.Summary);
    }
}
