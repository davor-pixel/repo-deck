using RepoDeck.Core.Git;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

public sealed class DeleteFixTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());

    public void Dispose() => _sandbox.Dispose();

    private string PushedClone(string name)
    {
        _sandbox.CloneWithFirstCommit("upstream");
        return _sandbox.Clone(name);
    }

    [Fact]
    public async Task Clean_pushed_clone_still_has_no_warnings()
    {
        var repo = PushedClone("clean");

        Assert.Empty(await _git.GetDeleteWarningsAsync(repo));
    }

    [Fact]
    public async Task Warns_about_ignored_files_with_a_count_and_examples()
    {
        var repo = PushedClone("ignoring");
        CommitFile(repo, ".gitignore", ".env\nbin/\nnode_modules/\n", "Ignore things");
        RunGit(repo, "push");
        WriteFile(repo, ".env", "SECRET=1\n");
        WriteFile(repo, "bin/app.dll", "x");
        WriteFile(repo, "node_modules/a/b/c/index.js", "x");
        WriteFile(repo, "node_modules/a/b/d/index.js", "x");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        var warning = Assert.Single(warnings);
        Assert.Contains("3 ignored files or folders", warning);
        Assert.Contains(".env", warning);
        Assert.Contains("bin/", warning);
        Assert.Contains("node_modules/", warning);
        Assert.Contains("not in Git and will be lost", warning);
    }

    [Fact]
    public async Task Ignored_warning_uses_the_singular_for_one_entry()
    {
        var repo = PushedClone("one");
        CommitFile(repo, ".gitignore", ".env\n", "Ignore env");
        RunGit(repo, "push");
        WriteFile(repo, ".env", "x");

        var warning = Assert.Single(await _git.GetDeleteWarningsAsync(repo));

        Assert.Equal("1 ignored file or folder (such as .env) is not in Git and will be lost.", warning);
    }

    [Fact]
    public async Task Warns_that_linked_worktrees_will_stop_working()
    {
        var repo = PushedClone("main-tree");
        var linked = Path.Combine(_sandbox.Root, "linked-tree");
        RunGit(repo, "worktree", "add", "-b", "feature", linked);
        RunGit(linked, "push", "-u", "origin", "feature");

        var warnings = await _git.GetDeleteWarningsAsync(repo);

        var warning = Assert.Single(warnings);
        Assert.Contains("1 linked worktree", warning);
        Assert.Contains("linked-tree", warning);
        Assert.Contains("will stop working", warning);
    }

    [Fact]
    public async Task Deleting_a_linked_worktree_explains_where_its_commits_live()
    {
        var repo = PushedClone("main-tree");
        var linked = Path.Combine(_sandbox.Root, "linked-tree");
        RunGit(repo, "worktree", "add", "-b", "feature", linked);
        CommitFile(linked, "work.txt", "w", "Unpushed work");
        WriteFile(repo, "stash.txt", "s");
        RunGit(repo, "add", "stash.txt");
        RunGit(repo, "stash");

        var warnings = await _git.GetDeleteWarningsAsync(linked);

        var warning = Assert.Single(warnings);
        Assert.Contains("linked Git worktree", warning);
        Assert.Contains("main-tree", warning);
        Assert.Contains("which is not deleted", warning);
        Assert.Contains("git worktree prune", warning);
        Assert.DoesNotContain(warnings, w => w.Contains("remote") || w.Contains("stash") || w.Contains("commit on"));
    }

    [Fact]
    public async Task A_linked_worktree_still_warns_about_its_uncommitted_files()
    {
        var repo = PushedClone("main-tree");
        var linked = Path.Combine(_sandbox.Root, "linked-tree");
        RunGit(repo, "worktree", "add", "-b", "feature", linked);
        WriteFile(linked, "loose.txt", "x");

        var warnings = await _git.GetDeleteWarningsAsync(linked);

        Assert.Contains(warnings, w => w.Contains("1 uncommitted change"));
        Assert.Contains(warnings, w => w.Contains("linked Git worktree"));
    }
}
