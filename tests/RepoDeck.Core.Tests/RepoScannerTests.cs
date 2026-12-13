using RepoDeck.Core.Scanning;

namespace RepoDeck.Core.Tests;

public sealed class RepoScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "repodeck-scan", Guid.NewGuid().ToString("N"));

    public RepoScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Makes a repository at a "/"-separated relative path, built with the platform's own separator.</summary>
    private string MakeRepo(string relative, bool gitFile = false)
    {
        var path = Path.Combine([_root, .. relative.Split('/')]);
        Directory.CreateDirectory(path);
        if (gitFile)
        {
            File.WriteAllText(Path.Combine(path, ".git"), "gitdir: ../somewhere\n");
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(path, ".git"));
        }

        return path;
    }

    [Fact]
    public void Finds_repositories_within_depth_and_skips_noise()
    {
        var alpha = MakeRepo("Alpha");
        var nested = MakeRepo("group/beta");
        var worktree = MakeRepo("group/wt", gitFile: true);
        MakeRepo("Alpha/inner");                 // inside a repository: not listed
        MakeRepo("tool/node_modules/pkg");       // package folder: skipped
        MakeRepo(".hidden/repo");                // dot folder: skipped
        MakeRepo("a/b/c/too-deep");              // depth 4: skipped with depth 3
        Directory.CreateDirectory(Path.Combine(_root, "empty"));

        var found = RepoScanner.FindRepositories(_root, maxDepth: 3);

        Assert.Equal(new[] { alpha, nested, worktree }, found);
    }

    [Fact]
    public void Root_that_is_a_repository_is_listed_by_its_folder_name()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));

        var found = RepoScanner.FindRepositories(_root);

        Assert.Equal(new[] { _root }, found);
        Assert.Equal(new DirectoryInfo(_root).Name, RepoScanner.DisplayName(_root, _root));
    }

    [Fact]
    public void Display_name_is_the_path_below_the_root()
    {
        var path = MakeRepo("group/beta");

        Assert.Equal(Path.Combine("group", "beta"), RepoScanner.DisplayName(_root, path));
    }

    [Fact]
    public void Missing_root_gives_no_repositories()
    {
        Assert.Empty(RepoScanner.FindRepositories(Path.Combine(_root, "nope")));
    }
}
