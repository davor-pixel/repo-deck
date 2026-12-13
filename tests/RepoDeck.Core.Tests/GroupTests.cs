using RepoDeck.Core.Git;
using RepoDeck.Core.Scanning;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;
using static RepoDeck.Core.Tests.GitSandbox;

namespace RepoDeck.Core.Tests;

/// <summary>The three views (Flat, By folder, My groups), your own groups and the theme setting.
/// Every repository here lives in the test's own temporary folder.</summary>
public sealed class GroupTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly GitService _git = new(new GitRunner());
    private readonly ViewModelTests.FakePrompts _prompts = new();

    public void Dispose() => _sandbox.Dispose();

    private string SettingsPath => Path.Combine(_sandbox.Root, "settings", "settings.json");

    private string P(params string[] parts) => Path.Combine([_sandbox.Root, .. parts]);

    private MainViewModel NewMain(AppSettings settings) =>
        new(_git, _prompts, settings, SettingsPath, searchRoots: () => []);

    private AppSettings ThreeRepos(RepoView view = RepoView.Folder) => new()
    {
        RootFolder = P("projects"),
        AutoFetch = false,
        View = view,
        Repositories = [P("projects", "accounts", "api-client"), P("projects", "accounts", "shared"), P("projects", "PhotoApp")],
    };

    private static RepoRowViewModel Row(MainViewModel main, string name) =>
        main.Repos.Single(r => r.Path.EndsWith(name, StringComparison.Ordinal));

    private static RepoGroupViewModel Group(MainViewModel main, string name) =>
        main.Groups.Single(g => g.Name == name);

    private static string[] Names(RepoGroupViewModel group) =>
        group.Rows.Select(r => System.IO.Path.GetFileName(r.Path)).ToArray();

    [Fact]
    public void Default_group_is_the_parent_folder_name()
    {
        Assert.Equal("accounts", RepoGrouping.DefaultGroup(P("projects", "accounts", "api-client")));
        Assert.Equal("projects", RepoGrouping.DefaultGroup(P("projects", "PhotoApp") + Path.DirectorySeparatorChar));
    }

    [Fact]
    public async Task Folder_view_is_the_default_and_groups_by_folder_sorted_by_name()
    {
        Assert.Equal(RepoView.Folder, new AppSettings().View);
        var main = NewMain(ThreeRepos());
        await main.InitializeAsync();

        Assert.Equal(["accounts", "projects"], main.Groups.Select(g => g.Name));
        Assert.Equal(["api-client", "shared"], Names(main.Groups[0]));
        Assert.All(main.Groups, g => Assert.True(g.IsExpanded));
        Assert.All(main.Groups, g => Assert.False(g.AcceptsDrops));
        Assert.Equal(3, main.Repos.Count);
    }

    [Fact]
    public async Task Flat_view_has_no_groups()
    {
        var main = NewMain(ThreeRepos(RepoView.Flat));
        await main.InitializeAsync();

        Assert.Empty(main.Groups);
        Assert.False(main.Features.IsGrouped);
        Assert.Equal(3, main.Repos.Count);
    }

    [Fact]
    public async Task My_groups_starts_with_everything_in_ungrouped()
    {
        var main = NewMain(ThreeRepos(RepoView.Custom));
        await main.InitializeAsync();

        var ungrouped = Assert.Single(main.Groups);
        Assert.Equal(RepoGrouping.UngroupedName, ungrouped.Name);
        Assert.True(ungrouped.IsUngrouped);
        Assert.True(ungrouped.AcceptsDrops);
        Assert.Equal(3, ungrouped.Count);
    }

    [Fact]
    public async Task Switching_views_keeps_your_groups_and_is_saved()
    {
        var main = NewMain(ThreeRepos());
        await main.InitializeAsync();
        main.Features.IsViewCustom = true;
        main.MoveToGroup(Row(main, "PhotoApp"), "Photos");

        main.Features.IsViewFolder = true;
        Assert.Equal(["accounts", "projects"], main.Groups.Select(g => g.Name));
        main.Features.IsViewFlat = true;
        Assert.Empty(main.Groups);
        Assert.Equal(RepoView.Flat, AppSettings.Load(SettingsPath).View);
        main.Features.IsViewCustom = true;

        Assert.Equal(["Photos", RepoGrouping.UngroupedName], main.Groups.Select(g => g.Name));
        Assert.Equal(["PhotoApp"], Names(Group(main, "Photos")));
        Assert.Equal(RepoView.Custom, AppSettings.Load(SettingsPath).View);
    }

    [Fact]
    public async Task Add_group_keeps_an_empty_group_to_drop_into_and_refuses_a_taken_name()
    {
        var main = NewMain(ThreeRepos());
        await main.InitializeAsync();

        _prompts.GroupAnswer = "Accounts";
        await main.AddGroupCommand.ExecuteAsync();

        Assert.True(main.Features.IsViewCustom);
        Assert.False(_prompts.LastGroupQuestion!.Value.OfferUngrouped);
        var accounts = Group(main, "Accounts");
        Assert.True(accounts.IsEmpty);
        Assert.True(accounts.AcceptsDrops);
        Assert.False(main.AddGroup("accounts"));
        Assert.False(main.AddGroup(RepoGrouping.UngroupedName));
        Assert.Equal(["Accounts"], AppSettings.Load(SettingsPath).CustomGroups!.Select(g => g.Name));
    }

    [Fact]
    public async Task Move_to_group_creates_the_group_and_an_empty_answer_goes_to_ungrouped()
    {
        var main = NewMain(ThreeRepos(RepoView.Custom));
        await main.InitializeAsync();
        var photo = Row(main, "PhotoApp");

        _prompts.GroupAnswer = "Photos";
        await photo.MoveToGroupCommand.ExecuteAsync();

        Assert.False(_prompts.LastGroupQuestion!.Value.OfferUngrouped);
        Assert.Equal(["Photos", RepoGrouping.UngroupedName], main.Groups.Select(g => g.Name));
        Assert.Equal("Photos", main.CustomGroupOf(photo.Path));
        Assert.Equal("Photos", AppSettings.Load(SettingsPath).CustomGroups!.Single().Name);

        _prompts.GroupAnswer = string.Empty;
        await photo.MoveToGroupCommand.ExecuteAsync();

        Assert.True(_prompts.LastGroupQuestion!.Value.OfferUngrouped);
        Assert.Null(main.CustomGroupOf(photo.Path));
        Assert.Equal(3, Group(main, RepoGrouping.UngroupedName).Count);
        Assert.True(Group(main, "Photos").IsEmpty);
    }

    [Fact]
    public async Task Cancelling_the_group_question_changes_nothing()
    {
        var main = NewMain(ThreeRepos(RepoView.Custom));
        await main.InitializeAsync();

        _prompts.GroupAnswer = null;
        await main.Repos[0].MoveToGroupCommand.ExecuteAsync();

        Assert.Single(main.Groups);
        Assert.False(File.Exists(SettingsPath) && AppSettings.Load(SettingsPath).CustomGroups is not null);
    }

    [Fact]
    public async Task Dropping_reorders_within_a_group_and_moves_between_groups()
    {
        var main = NewMain(ThreeRepos(RepoView.Custom));
        await main.InitializeAsync();
        main.AddGroup("Work");
        main.AddGroup("Side");
        var work = Group(main, "Work");
        main.MoveRepository(Row(main, "api-client"), work);
        main.MoveRepository(Row(main, "shared"), Group(main, "Work"));
        main.MoveRepository(Row(main, "PhotoApp"), Group(main, "Work"));
        Assert.Equal(["api-client", "shared", "PhotoApp"], Names(Group(main, "Work")));

        // Drop PhotoApp on top of api-client: it goes before it.
        main.MoveRepository(Row(main, "PhotoApp"), Group(main, "Work"), before: Row(main, "api-client"));
        Assert.Equal(["PhotoApp", "api-client", "shared"], Names(Group(main, "Work")));

        // Drop PhotoApp on shared: it moves down, before shared.
        main.MoveRepository(Row(main, "PhotoApp"), Group(main, "Work"), before: Row(main, "shared"));
        Assert.Equal(["api-client", "PhotoApp", "shared"], Names(Group(main, "Work")));

        // Drop shared on the Side header: it moves to the end of Side.
        main.MoveRepository(Row(main, "shared"), Group(main, "Side"));
        Assert.Equal(["api-client", "PhotoApp"], Names(Group(main, "Work")));
        Assert.Equal(["shared"], Names(Group(main, "Side")));

        // Drop on Ungrouped takes it out of every group.
        main.MoveRepository(Row(main, "shared"), Group(main, RepoGrouping.UngroupedName));
        Assert.True(Group(main, "Side").IsEmpty);
        Assert.Equal(["shared"], Names(Group(main, RepoGrouping.UngroupedName)));

        // The order survives a restart.
        var again = NewMain(AppSettings.Load(SettingsPath));
        await again.InitializeAsync();
        Assert.Equal(["Work", "Side", RepoGrouping.UngroupedName], again.Groups.Select(g => g.Name));
        Assert.Equal(["api-client", "PhotoApp"], Names(Group(again, "Work")));
    }

    [Fact]
    public async Task Folder_groups_do_not_take_drops()
    {
        var main = NewMain(ThreeRepos());
        await main.InitializeAsync();

        main.MoveRepository(Row(main, "PhotoApp"), Group(main, "accounts"));

        Assert.Null(main.CustomGroupOf(Row(main, "PhotoApp").Path));
        Assert.Equal(["api-client", "shared"], Names(Group(main, "accounts")));
    }

    [Fact]
    public async Task Rename_keeps_the_repositories_and_the_collapsed_state()
    {
        var main = NewMain(ThreeRepos(RepoView.Custom));
        await main.InitializeAsync();
        main.MoveToGroup(Row(main, "api-client"), "accounts");
        main.MoveToGroup(Row(main, "shared"), "accounts");
        Group(main, "accounts").IsExpanded = false;

        _prompts.GroupAnswer = "Accounts tools";
        await Group(main, "accounts").RenameCommand.ExecuteAsync();

        var renamed = Group(main, "Accounts tools");
        Assert.Equal(2, renamed.Count);
        Assert.False(renamed.IsExpanded);
        var saved = AppSettings.Load(SettingsPath);
        Assert.Equal(["Accounts tools"], saved.CollapsedCustomGroups!);
        Assert.Equal(["Accounts tools"], saved.CustomGroups!.Select(g => g.Name));
    }

    [Fact]
    public async Task Renaming_to_a_taken_name_merges_the_groups()
    {
        var main = NewMain(ThreeRepos(RepoView.Custom));
        await main.InitializeAsync();
        main.MoveToGroup(Row(main, "api-client"), "Accounts");
        main.MoveToGroup(Row(main, "shared"), "Tools");

        main.RenameGroup(Group(main, "Tools"), "accounts");

        Assert.Equal(["Accounts", RepoGrouping.UngroupedName], main.Groups.Select(g => g.Name));
        Assert.Equal(["api-client", "shared"], Names(Group(main, "Accounts")));
    }

    [Fact]
    public async Task Deleting_a_group_moves_its_repositories_to_ungrouped_and_keeps_every_folder()
    {
        var real = _sandbox.CloneWithFirstCommit("keep-me");
        var settings = ThreeRepos(RepoView.Custom);
        settings.Repositories!.Add(real);
        var main = NewMain(settings);
        await main.InitializeAsync();
        var keep = Row(main, "keep-me");
        main.MoveToGroup(keep, "Temp");
        main.MoveToGroup(Row(main, "PhotoApp"), "Temp");

        await Group(main, "Temp").DeleteCommand.ExecuteAsync();

        Assert.Equal([RepoGrouping.UngroupedName], main.Groups.Select(g => g.Name));
        Assert.Equal(4, main.Groups[0].Count);
        Assert.Contains("Ungrouped", main.StatusText, StringComparison.Ordinal);
        Assert.True(Directory.Exists(real));
        Assert.Equal(4, main.Repos.Count);
        Assert.Empty(AppSettings.Load(SettingsPath).CustomGroups ?? []);
    }

    [Fact]
    public async Task Folder_groups_cannot_be_renamed_or_deleted()
    {
        var main = NewMain(ThreeRepos());
        await main.InitializeAsync();

        Assert.False(main.Groups[0].RenameCommand.CanExecute(null));
        Assert.False(main.Groups[0].DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Collapsed_groups_are_remembered_per_view_after_a_restart()
    {
        var main = NewMain(ThreeRepos());
        await main.InitializeAsync();
        Group(main, "projects").IsExpanded = false;
        main.Features.IsViewCustom = true;
        main.MoveToGroup(Row(main, "PhotoApp"), "projects");
        Assert.True(Group(main, "projects").IsExpanded);
        Group(main, RepoGrouping.UngroupedName).IsExpanded = false;

        var again = NewMain(AppSettings.Load(SettingsPath));
        await again.InitializeAsync();
        Assert.True(Group(again, "projects").IsExpanded);
        Assert.False(Group(again, RepoGrouping.UngroupedName).IsExpanded);

        again.Features.IsViewFolder = true;
        Assert.False(Group(again, "projects").IsExpanded);
        Assert.True(Group(again, "accounts").IsExpanded);

        Group(again, "projects").IsExpanded = true;
        Assert.Null(AppSettings.Load(SettingsPath).CollapsedFolderGroups);
    }

    [Fact]
    public async Task Group_header_counts_repositories_that_need_attention()
    {
        var behind = _sandbox.CloneWithFirstCommit("work-behind");
        var ahead = _sandbox.Clone("pusher");
        CommitFile(ahead, "new.txt", "x", "new work");
        RunGit(ahead, "push", "origin", "main");
        RunGit(behind, "fetch");
        WriteFile(behind, "local.txt", "edit");

        var settings = new AppSettings
        {
            RootFolder = _sandbox.Root,
            AutoFetch = false,
            Repositories = [behind, P("missing", "gone")],
        };
        var main = NewMain(settings);
        await main.InitializeAsync();

        var group = main.Groups.Single(g => g.Rows.Any(r => RepoPaths.Same(r.Path, behind)));
        Assert.Equal(1, group.BehindCount);
        Assert.Equal(1, group.ChangedCount);
        Assert.Equal("1 behind · 1 with changes", group.AttentionText);
        var missing = Group(main, "missing");
        Assert.Equal("1 problem", missing.AttentionText);
        Assert.True(missing.HasAttention);
    }

    [Fact]
    public async Task Removing_the_last_repository_of_a_folder_group_drops_the_group()
    {
        var main = NewMain(ThreeRepos());
        await main.InitializeAsync();

        main.RemoveFromList(Row(main, "PhotoApp"));

        Assert.Equal(["accounts"], main.Groups.Select(g => g.Name));
    }

    [Fact]
    public async Task Removing_a_repository_from_the_list_takes_it_out_of_your_groups_too()
    {
        var main = NewMain(ThreeRepos(RepoView.Custom));
        await main.InitializeAsync();
        main.MoveToGroup(Row(main, "PhotoApp"), "Photos");

        main.RemoveFromList(Row(main, "PhotoApp"));

        Assert.True(Group(main, "Photos").IsEmpty);
        Assert.Empty(AppSettings.Load(SettingsPath).CustomGroups!.Single().Repositories);
    }

    [Fact]
    public void Old_group_settings_move_to_my_groups()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var photo = P("projects", "PhotoApp").Replace("\\", "\\\\", StringComparison.Ordinal);
        var client = P("projects", "accounts", "api-client").Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(SettingsPath, $$"""
            {
              "GroupRepos": true,
              "RepoGroups": { "{{photo}}": "Photos", "{{client}}": "Accounts tools" },
              "CollapsedGroups": [ "Photos" ],
              "Repositories": []
            }
            """);

        var loaded = AppSettings.Load(SettingsPath);

        Assert.Equal(RepoView.Custom, loaded.View);
        Assert.Equal(["Accounts tools", "Photos"], loaded.CustomGroups!.Select(g => g.Name));
        Assert.True(RepoPaths.Same(P("projects", "PhotoApp"), loaded.CustomGroups![1].Repositories.Single()));
        Assert.Equal(["Photos"], loaded.CollapsedCustomGroups!);
        Assert.Null(loaded.RepoGroups);

        loaded.Save(SettingsPath);
        var text = File.ReadAllText(SettingsPath);
        Assert.DoesNotContain("RepoGroups", text, StringComparison.Ordinal);
        Assert.DoesNotContain("GroupRepos", text, StringComparison.Ordinal);
        Assert.Contains("\"View\": \"Custom\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Old_setting_with_grouping_off_becomes_the_flat_view()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{ "GroupRepos": false, "Repositories": [] }""");

        Assert.Equal(RepoView.Flat, AppSettings.Load(SettingsPath).View);
    }

    [Fact]
    public void Theme_and_view_are_saved_and_loaded_by_name()
    {
        var settings = new AppSettings();
        var features = new FeatureToggles(settings) { IsThemeDark = true, IsViewFlat = true };
        features.IsThemeDark = false; // unticking the current theme keeps it
        features.IsViewFlat = false; // and the current view too
        features.CopyTo(settings);
        settings.Save(SettingsPath);

        var text = File.ReadAllText(SettingsPath);
        Assert.Contains("\"Theme\": \"Dark\"", text, StringComparison.Ordinal);
        Assert.Contains("\"View\": \"Flat\"", text, StringComparison.Ordinal);
        var loaded = AppSettings.Load(SettingsPath);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal(RepoView.Flat, loaded.View);
        Assert.Equal(AppTheme.System, new AppSettings().Theme);
    }

    [Fact]
    public void Unknown_theme_and_view_fall_back_and_keep_the_other_settings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{ "Theme": "Purple", "View": "Tree", "ShowPush": false, "Repositories": [] }""");

        var loaded = AppSettings.Load(SettingsPath);

        Assert.Equal(AppTheme.System, loaded.Theme);
        Assert.Equal(RepoView.Folder, loaded.View);
        Assert.False(loaded.ShowPush);
        Assert.NotNull(loaded.Repositories);
    }
}
