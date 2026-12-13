using RepoDeck.Core.Git;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>The filter box, the Needs attention switch and the "Not published" style labels on a row.
/// Real git in the test's own temporary folder.</summary>
public sealed class FilterTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly ViewModelTests.FakePrompts _prompts = new();
    private string? _seed;

    public void Dispose() => _sandbox.Dispose();

    private string P(params string[] parts) => Path.Combine([_sandbox.Root, .. parts]);

    /// <summary>A clone of the shared remote that tracks origin/main, inside a sub folder of the sandbox.</summary>
    private string MakeRepo(string folder, string name)
    {
        _seed ??= _sandbox.CloneWithFirstCommit("seed");
        var path = P(folder, name);
        RunGit(_sandbox.Root, "clone", _sandbox.RemotePath, path);
        Configure(path);
        return path;
    }

    private MainViewModel NewMain(RepoView view, params string[] repos) => new(_git, _prompts,
        new AppSettings { RootFolder = _sandbox.Root, AutoFetch = false, ShowPush = true, ShowCommit = true, View = view, Repositories = [.. repos] },
        settingsPath: null, searchRoots: () => []);

    private static RepoRowViewModel Row(MainViewModel main, string name) =>
        main.Repos.Single(r => System.IO.Path.GetFileName(r.Path) == name);

    private static string[] Visible(MainViewModel main) =>
        main.Repos.Where(r => r.IsVisible).Select(r => System.IO.Path.GetFileName(r.Path)).ToArray();

    /// <summary>alpha: behind, changed. beta: ahead, clean, missing folder (an error row).</summary>
    private async Task<MainViewModel> FiveRepos(RepoView view = RepoView.Flat)
    {
        var behind = MakeRepo("alpha", "behind");
        var changed = MakeRepo("alpha", "changed");
        var ahead = MakeRepo("beta", "ahead");
        var clean = MakeRepo("beta", "clean");
        CommitFile(_seed!, "news.txt", "n", "News");
        RunGit(_seed!, "push");
        RunGit(behind, "fetch");
        WriteFile(changed, "wip.txt", "w");
        CommitFile(ahead, "mine.txt", "m", "Mine");

        var main = NewMain(view, behind, changed, ahead, clean, P("beta", "missing"));
        await main.InitializeAsync();
        return main;
    }

    [Fact]
    public async Task Without_a_filter_every_row_shows_and_the_count_is_plain()
    {
        var main = await FiveRepos();

        Assert.False(main.IsFiltering);
        Assert.All(main.Repos, r => Assert.True(r.IsVisible));
        Assert.Equal("5", main.RepoCountText);
        Assert.False(main.HasNoMatches);
    }

    [Fact]
    public async Task Text_filter_matches_name_folder_and_branch_ignoring_case()
    {
        var main = await FiveRepos();
        RunGit(Row(main, "clean").Path, "switch", "-c", "release-2026");
        await Row(main, "clean").RefreshAsync();

        main.FilterText = "CHANGED";
        Assert.Equal(["changed"], Visible(main));

        main.FilterText = "beta";
        Assert.Equal(["ahead", "clean", "missing"], Visible(main));

        main.FilterText = "release";
        Assert.Equal(["clean"], Visible(main));
    }

    [Fact]
    public async Task Several_words_must_all_match()
    {
        var main = await FiveRepos();

        main.FilterText = "alpha behind";
        Assert.Equal(["behind"], Visible(main));

        main.FilterText = "  alpha   beta ";
        Assert.Empty(Visible(main));
    }

    [Fact]
    public async Task Count_reads_N_of_M_while_filtering()
    {
        var main = await FiveRepos();

        main.FilterText = "alpha";
        Assert.Equal("2 of 5", main.RepoCountText);

        main.FilterText = string.Empty;
        Assert.Equal("5", main.RepoCountText);

        main.NeedsAttentionOnly = true;
        Assert.Equal("4 of 5", main.RepoCountText);
    }

    [Fact]
    public async Task Needs_attention_shows_behind_changed_ahead_and_error_rows_only()
    {
        var main = await FiveRepos();

        Assert.True(Row(main, "behind").NeedsAttention);
        Assert.True(Row(main, "changed").NeedsAttention);
        Assert.True(Row(main, "ahead").NeedsAttention);
        Assert.True(Row(main, "missing").NeedsAttention);
        Assert.False(Row(main, "clean").NeedsAttention);
        Assert.Equal(4, main.AttentionCount);

        main.NeedsAttentionOnly = true;

        Assert.Equal(["ahead", "behind", "changed", "missing"], Visible(main).Order());
        Assert.False(Row(main, "clean").IsVisible);
    }

    [Fact]
    public async Task Text_and_needs_attention_work_together()
    {
        var main = await FiveRepos();

        main.NeedsAttentionOnly = true;
        main.FilterText = "beta";

        Assert.Equal(["ahead", "missing"], Visible(main).Order());
    }

    [Fact]
    public async Task Folder_view_hides_groups_without_matches_and_counts_the_matching_rows()
    {
        var main = await FiveRepos(RepoView.Folder);
        var alpha = main.Groups.Single(g => g.Name == "alpha");
        var beta = main.Groups.Single(g => g.Name == "beta");
        Assert.Equal("2", alpha.CountText);
        Assert.Equal("3", beta.CountText);

        main.FilterText = "nothing matches this";
        Assert.False(alpha.IsShown);
        Assert.False(beta.IsShown);

        main.FilterText = "beta clean";
        Assert.False(alpha.IsShown);
        Assert.True(beta.IsShown);
        Assert.Equal("1", beta.CountText);
        Assert.Equal(3, beta.Rows.Count);

        main.FilterText = string.Empty;
        Assert.True(alpha.IsShown);
        Assert.Equal("2", alpha.CountText);
        Assert.Equal("3", beta.CountText);
    }

    [Fact]
    public async Task Custom_view_hides_empty_groups_while_filtering_and_ungrouped_still_works()
    {
        var main = await FiveRepos(RepoView.Custom);
        main.AddGroup("Empty");
        main.MoveToGroup(Row(main, "behind"), "Work");

        main.NeedsAttentionOnly = true;

        var work = main.Groups.Single(g => g.Name == "Work");
        var empty = main.Groups.Single(g => g.Name == "Empty");
        var ungrouped = main.Groups.Single(g => g.IsUngrouped);
        Assert.True(work.IsShown);
        Assert.False(empty.IsShown);
        Assert.True(ungrouped.IsShown);
        Assert.Equal("3", ungrouped.CountText);

        await main.ClearFilterCommand.ExecuteAsync();
        Assert.True(empty.IsShown);
    }

    [Fact]
    public async Task Group_header_mentions_ahead_and_counts_only_shown_rows()
    {
        var main = await FiveRepos(RepoView.Folder);
        var beta = main.Groups.Single(g => g.Name == "beta");

        Assert.Equal("1 ahead · 1 problem", beta.AttentionText);
        Assert.True(beta.HasAttention);

        main.FilterText = "clean";
        Assert.Equal(string.Empty, beta.AttentionText);

        main.FilterText = "ahead";
        Assert.Equal("1 ahead", beta.AttentionText);
    }

    [Fact]
    public async Task Filtering_keeps_the_same_row_and_group_objects_and_their_state()
    {
        var main = await FiveRepos(RepoView.Folder);
        var rows = main.Repos.ToList();
        var groups = main.Groups.ToList();
        var changed = Row(main, "changed");
        await changed.RefreshAsync();
        await changed.CommitCommand.ExecuteAsync(); // no commit message in the fake prompt: nothing happens
        var message = changed.Message;

        main.FilterText = "alpha";
        main.NeedsAttentionOnly = true;
        main.FilterText = "zzz";
        await main.ClearFilterCommand.ExecuteAsync();

        Assert.Equal(rows, main.Repos);
        Assert.Equal(groups, main.Groups);
        Assert.All(rows.Zip(main.Repos), p => Assert.Same(p.First, p.Second));
        Assert.Equal(message, changed.Message);
        Assert.All(main.Repos, r => Assert.True(r.IsVisible));
    }

    [Fact]
    public async Task Clearing_the_filter_restores_everything_and_the_empty_message_goes_away()
    {
        var main = await FiveRepos();

        main.FilterText = "no such repository";
        Assert.Empty(Visible(main));
        Assert.True(main.HasNoMatches);
        Assert.True(main.HasRepos);
        Assert.Equal("0 of 5", main.RepoCountText);

        await main.ClearFilterCommand.ExecuteAsync();

        Assert.Equal(string.Empty, main.FilterText);
        Assert.False(main.NeedsAttentionOnly);
        Assert.False(main.IsFiltering);
        Assert.False(main.HasNoMatches);
        Assert.Equal(5, Visible(main).Length);
        Assert.Equal("5", main.RepoCountText);
    }

    [Fact]
    public void An_empty_list_is_not_reported_as_no_matches()
    {
        var main = NewMain(RepoView.Flat);
        main.FilterText = "abc";

        Assert.False(main.HasRepos);
        Assert.False(main.HasNoMatches);
    }

    [Fact]
    public async Task A_row_that_stops_needing_attention_leaves_the_filtered_view_after_its_refresh()
    {
        var main = await FiveRepos();
        main.NeedsAttentionOnly = true;
        var behind = Row(main, "behind");
        Assert.True(behind.IsVisible);
        var before = main.AttentionCount;

        await behind.PullCommand.ExecuteAsync();

        Assert.False(behind.IsError, behind.Message);
        Assert.False(behind.NeedsAttention);
        Assert.False(behind.IsVisible);
        Assert.Equal(before - 1, main.AttentionCount);
        Assert.Equal("3 of 5", main.RepoCountText);
    }

    [Fact]
    public async Task A_row_that_starts_needing_attention_appears_after_its_refresh()
    {
        var main = await FiveRepos();
        main.NeedsAttentionOnly = true;
        var clean = Row(main, "clean");
        Assert.False(clean.IsVisible);

        WriteFile(clean.Path, "edit.txt", "e");
        await clean.RefreshAsync();

        Assert.True(clean.IsVisible);
    }

    [Fact]
    public async Task Switching_branch_updates_the_text_filter_match()
    {
        var main = await FiveRepos();
        var clean = Row(main, "clean");
        main.FilterText = "hotfix";
        Assert.False(clean.IsVisible);

        RunGit(clean.Path, "switch", "-c", "hotfix");
        await clean.RefreshAsync();

        Assert.True(clean.IsVisible);
    }

    [Fact]
    public async Task Hidden_rows_are_still_used_by_pull_all()
    {
        var main = await FiveRepos();
        main.FilterText = "clean";
        var behind = Row(main, "behind");
        Assert.False(behind.IsVisible);

        await main.PullAllAsync();

        Assert.Equal(0, (await _git.GetStatusAsync(behind.Path)).Behind);
    }

    [Fact]
    public async Task Rows_added_while_filtering_get_the_filter_applied()
    {
        var main = await FiveRepos();
        main.FilterText = "alpha";
        var extra = MakeRepo("beta", "extra");

        await main.AddRepositoriesAsync([extra]);

        Assert.False(Row(main, "extra").IsVisible);
        Assert.Equal("2 of 6", main.RepoCountText);
    }

    // The label that replaces the behind and ahead pills

    [Fact]
    public async Task A_normal_tracking_branch_shows_the_pills_and_no_label()
    {
        var main = await FiveRepos();
        var clean = Row(main, "clean");

        Assert.True(clean.ShowCounts);
        Assert.False(clean.ShowUpstreamChip);
        Assert.Equal(string.Empty, clean.UpstreamChipText);
        Assert.Equal("0", clean.BehindText);
        Assert.Equal("0", clean.AheadText);
    }

    [Fact]
    public void A_row_whose_status_is_not_read_yet_shows_the_pills()
    {
        var row = new RepoRowViewModel(_sandbox.Root, "x", _git, _prompts);

        Assert.True(row.ShowCounts);
        Assert.Equal(string.Empty, row.UpstreamChipText);
    }

    [Fact]
    public async Task A_branch_without_an_upstream_says_Not_published()
    {
        var main = await FiveRepos();
        var clean = Row(main, "clean");
        RunGit(clean.Path, "switch", "-c", "local-only");

        await clean.RefreshAsync();

        Assert.Equal("Not published", clean.UpstreamChipText);
        Assert.True(clean.ShowUpstreamChip);
        Assert.False(clean.ShowCounts);
        Assert.Contains("Push", clean.UpstreamChipTip);
        Assert.Equal("Not published", clean.UpstreamText);
    }

    [Fact]
    public async Task A_deleted_remote_branch_says_Remote_branch_gone()
    {
        var main = await FiveRepos();
        var clean = Row(main, "clean");
        RunGit(clean.Path, "switch", "-c", "topic");
        CommitFile(clean.Path, "t.txt", "t", "Topic");
        RunGit(clean.Path, "push", "-u", "origin", "topic");
        RunGit(_sandbox.RemotePath, "branch", "-D", "topic");
        RunGit(clean.Path, "fetch", "--prune");
        await clean.RefreshAsync();

        Assert.Equal("Remote gone", clean.UpstreamChipText);
        Assert.False(clean.ShowCounts);
        Assert.NotEqual(string.Empty, clean.UpstreamChipTip);
    }

    [Fact]
    public async Task A_detached_head_says_Detached()
    {
        var main = await FiveRepos();
        var clean = Row(main, "clean");
        RunGit(clean.Path, "switch", "--detach", "HEAD");

        await clean.RefreshAsync();

        Assert.Equal("Detached", clean.UpstreamChipText);
        Assert.False(clean.ShowCounts);
        Assert.NotEqual(string.Empty, clean.UpstreamChipTip);
    }

    [Fact]
    public async Task The_label_goes_away_once_the_branch_is_pushed()
    {
        var main = await FiveRepos();
        var clean = Row(main, "clean");
        RunGit(clean.Path, "switch", "-c", "later");
        await clean.RefreshAsync();
        Assert.True(clean.ShowUpstreamChip);

        await clean.PushCommand.ExecuteAsync();

        Assert.False(clean.IsError, clean.Message);
        Assert.False(clean.ShowUpstreamChip);
        Assert.True(clean.ShowCounts);
    }
}
