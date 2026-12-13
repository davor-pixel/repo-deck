using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>The list of changes the Commit window shows.</summary>
public sealed class ChangeListTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public void Dispose() => _sandbox.Dispose();

    private static FeatureToggles CommitOn() => new(new AppSettings { ShowPush = true, ShowCommit = true });

    // ---- parsing ----

    [Fact]
    public void Parser_reads_each_kind_and_skips_ignored_entries()
    {
        var output = " M a.txt\0A  b.txt\0 D c.txt\0?? d/\0R  new name.txt\0old name.txt\0UU e.txt\0!! ignored.log\0MM f.txt\0";

        var files = ChangeListParser.Parse(output);

        Assert.Equal(
        [
            new ChangedFile(ChangeKind.Changed, "a.txt"),
            new ChangedFile(ChangeKind.New, "b.txt"),
            new ChangedFile(ChangeKind.Deleted, "c.txt"),
            new ChangedFile(ChangeKind.New, "d/"),
            new ChangedFile(ChangeKind.Renamed, "new name.txt", "old name.txt"),
            new ChangedFile(ChangeKind.Conflict, "e.txt"),
            new ChangedFile(ChangeKind.Changed, "f.txt"),
        ], files);
    }

    [Fact]
    public void Parser_handles_empty_output_and_a_rename_cut_short()
    {
        Assert.Empty(ChangeListParser.Parse(string.Empty));
        Assert.Equal([new ChangedFile(ChangeKind.Renamed, "b.txt")], ChangeListParser.Parse("R  b.txt\0"));
    }

    [Fact]
    public void Display_text_shows_both_paths_of_a_rename()
    {
        Assert.Equal("a.txt → b.txt", new ChangedFile(ChangeKind.Renamed, "b.txt", "a.txt").DisplayPath);
        Assert.Equal("b.txt", new ChangedFile(ChangeKind.New, "b.txt").DisplayPath);
        Assert.Equal("Renamed", new ChangedFile(ChangeKind.Renamed, "b", "a").Label);
    }

    // ---- real git ----

    [Fact]
    public async Task A_changed_file_is_listed_as_changed()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "README.md", "changed\n");

        Assert.Equal([new ChangedFile(ChangeKind.Changed, "README.md")], await _git.ListChangesAsync(a));
    }

    [Fact]
    public async Task A_new_file_is_listed_as_new()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");

        Assert.Equal([new ChangedFile(ChangeKind.New, "x.txt")], await _git.ListChangesAsync(a));
    }

    [Fact]
    public async Task A_new_folder_is_one_entry_with_a_trailing_slash()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "newdir/one.txt", "1");
        WriteFile(a, "newdir/two.txt", "2");
        WriteFile(a, "newdir/deeper/three.txt", "3");

        var files = await _git.ListChangesAsync(a);

        Assert.Equal([new ChangedFile(ChangeKind.New, "newdir/")], files);
        Assert.Equal(1, (await _git.GetStatusAsync(a)).ChangedFiles);
    }

    [Fact]
    public async Task A_deleted_file_is_listed_as_deleted()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        File.Delete(Path.Combine(a, "README.md"));

        Assert.Equal([new ChangedFile(ChangeKind.Deleted, "README.md")], await _git.ListChangesAsync(a));
    }

    [Fact]
    public async Task A_rename_is_one_entry_with_both_paths()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        Directory.CreateDirectory(Path.Combine(a, "docs"));
        RunGit(a, "mv", "README.md", "docs/README renamed.md");

        var files = await _git.ListChangesAsync(a);

        Assert.Equal([new ChangedFile(ChangeKind.Renamed, "docs/README renamed.md", "README.md")], files);
        Assert.Equal(1, (await _git.GetStatusAsync(a)).ChangedFiles);
    }

    [Fact]
    public async Task A_file_changed_both_staged_and_unstaged_is_one_entry()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "README.md", "staged\n");
        RunGit(a, "add", "README.md");
        WriteFile(a, "README.md", "staged and then edited\n");

        Assert.Equal([new ChangedFile(ChangeKind.Changed, "README.md")], await _git.ListChangesAsync(a));
    }

    [Fact]
    public async Task Paths_with_spaces_and_non_ascii_characters_come_back_as_they_are()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "my notes.txt", "1");
        WriteFile(a, "čokolada šljiva.txt", "2");
        WriteFile(a, "dir with space/日本語.txt", "3");

        var files = await _git.ListChangesAsync(a);

        Assert.Equal(
        [
            new ChangedFile(ChangeKind.New, "dir with space/"),
            new ChangedFile(ChangeKind.New, "my notes.txt"),
            new ChangedFile(ChangeKind.New, "čokolada šljiva.txt"),
        ], files);
    }

    [Fact]
    public async Task The_list_has_exactly_as_many_entries_as_the_changed_count()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        CommitFile(a, "keep.txt", "k", "Add keep");
        CommitFile(a, "gone.txt", "g", "Add gone");
        CommitFile(a, "move me.txt", "m", "Add move me");
        CommitFile(a, "both.txt", "b", "Add both");
        WriteFile(a, "keep.txt", "k2");
        File.Delete(Path.Combine(a, "gone.txt"));
        RunGit(a, "mv", "move me.txt", "moved.txt");
        WriteFile(a, "both.txt", "b2");
        RunGit(a, "add", "both.txt");
        WriteFile(a, "both.txt", "b3");
        WriteFile(a, "fresh.txt", "f");
        WriteFile(a, "fresh dir/a.txt", "a");
        WriteFile(a, "fresh dir/b.txt", "b");

        var files = await _git.ListChangesAsync(a);
        var status = await _git.GetStatusAsync(a);

        Assert.Equal(status.ChangedFiles, files.Count);
        Assert.Equal(6, files.Count);
        Assert.Contains(new ChangedFile(ChangeKind.New, "fresh dir/"), files);
    }

    [Fact]
    public async Task A_clean_repository_has_an_empty_list()
    {
        var a = _sandbox.CloneWithFirstCommit("a");

        Assert.Empty(await _git.ListChangesAsync(a));
    }

    [Fact]
    public async Task Listing_a_folder_that_is_not_a_repository_throws_a_git_exception()
    {
        var plain = Path.Combine(_sandbox.Root, "plain");
        Directory.CreateDirectory(plain);

        await Assert.ThrowsAsync<GitException>(() => _git.ListChangesAsync(plain));
    }

    // ---- the row ----

    [Fact]
    public async Task The_row_gives_the_prompt_the_list_and_its_count_matches_the_row()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        WriteFile(a, "newdir/y.txt", "y");
        File.Delete(Path.Combine(a, "README.md"));
        var row = new RepoRowViewModel(a, "a", _git, _prompts, CommitOn());
        await row.RefreshAsync();
        _prompts.CommitMessage = "Everything";

        await row.CommitCommand.ExecuteAsync();

        Assert.Equal(("a", 3), _prompts.LastCommitQuestion);
        Assert.NotNull(_prompts.LastCommitChanges);
        Assert.Equal(
        [
            new ChangedFile(ChangeKind.Deleted, "README.md"),
            new ChangedFile(ChangeKind.New, "newdir/"),
            new ChangedFile(ChangeKind.New, "x.txt"),
        ], _prompts.LastCommitChanges);
        Assert.Equal("Committed", row.Message);
        Assert.Equal(0, row.ChangedFiles);
    }

    /// <summary>Lets everything through except the list of changes (status with -z), which fails.</summary>
    private sealed class NoListRunner : IGitRunner
    {
        private readonly GitRunner _inner = new();

        public Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null) =>
            args.Contains("-z")
                ? Task.FromResult(GitResult.Fail("fatal: could not read the list"))
                : _inner.RunAsync(workingDirectory, args, cancellationToken, timeout);
    }

    [Fact]
    public async Task When_the_list_cannot_be_read_the_dialog_still_opens_with_the_count_only()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        WriteFile(a, "y.txt", "y");
        var row = new RepoRowViewModel(a, "a", new GitService(new NoListRunner()), _prompts, CommitOn());
        await row.RefreshAsync();
        _prompts.CommitMessage = "Add both";

        await row.CommitCommand.ExecuteAsync();

        Assert.Equal(("a", 2), _prompts.LastCommitQuestion);
        Assert.Null(_prompts.LastCommitChanges);
        Assert.Equal("Committed", row.Message);
        Assert.Equal(0, row.ChangedFiles);
        Assert.False(row.IsBusy);
    }

    [Fact]
    public async Task The_row_stays_busy_while_the_list_loads_and_later_work_waits_its_turn()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        var row = new RepoRowViewModel(a, "a", _git, _prompts, CommitOn());
        await row.RefreshAsync();
        _prompts.CommitMessage = null;
        var busyInDialog = false;
        _prompts.WhileAskingCommitMessage = () => busyInDialog = row.IsBusy;

        var commit = row.CommitCommand.ExecuteAsync();
        var busyAtOnce = row.IsBusy; // the list is still loading
        var refresh = row.RefreshAsync(keepResult: true);
        await commit;
        await refresh;

        Assert.True(busyAtOnce);
        Assert.True(busyInDialog);
        Assert.False(row.IsBusy);
    }

    [Fact]
    public async Task Commit_says_so_when_the_changes_are_gone_by_the_time_the_list_is_read()
    {
        var a = _sandbox.CloneWithFirstCommit("a");
        WriteFile(a, "x.txt", "x");
        var row = new RepoRowViewModel(a, "a", _git, _prompts, CommitOn());
        await row.RefreshAsync();
        File.Delete(Path.Combine(a, "x.txt"));
        _prompts.CommitMessage = "Never asked";

        await row.CommitCommand.ExecuteAsync();

        Assert.Null(_prompts.LastCommitQuestion);
        Assert.Equal("Nothing to commit.", row.Message);
        Assert.False(row.IsError);
        Assert.Equal(0, row.ChangedFiles);
    }
}
