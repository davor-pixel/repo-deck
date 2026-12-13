using RepoDeck.Core.Settings;

namespace RepoDeck.Core.Tests;

public sealed class SettingsFixTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "repodeck-settingsfix", Guid.NewGuid().ToString("N"));
    private string Path_ => Path.Combine(_dir, "settings.json");
    private string BadPath => Path.Combine(_dir, "settings.bad.json");

    public SettingsFixTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private AppSettings LoadJson(string json)
    {
        File.WriteAllText(Path_, json);
        return AppSettings.Load(Path_);
    }

    // ---- Bug 7: broken file is kept ----

    [Fact]
    public void Broken_file_is_kept_as_bad_json_and_reported()
    {
        const string broken = "{ \"Repositories\": [ \"C:\\\\a\" ], oops";
        File.WriteAllText(Path_, broken);

        var result = AppSettings.LoadWithReport(Path_);

        Assert.Equal(AppSettings.DefaultRootFolder, result.Settings.RootFolder);
        Assert.Null(result.Settings.Repositories);
        Assert.Equal(broken, File.ReadAllText(BadPath));
        Assert.False(File.Exists(Path_));
        Assert.NotNull(result.Problem);
        Assert.Contains(BadPath, result.Problem);
    }

    [Fact]
    public void Older_bad_file_is_replaced()
    {
        File.WriteAllText(BadPath, "old");
        File.WriteAllText(Path_, "{ nope");

        AppSettings.LoadWithReport(Path_);

        Assert.Equal("{ nope", File.ReadAllText(BadPath));
    }

    [Fact]
    public void Saving_after_a_broken_load_does_not_touch_the_kept_file()
    {
        File.WriteAllText(Path_, "{ nope");
        var settings = AppSettings.LoadWithReport(Path_).Settings;

        settings.Save(Path_);

        Assert.Equal("{ nope", File.ReadAllText(BadPath));
        Assert.Equal(AppSettings.DefaultRootFolder, AppSettings.Load(Path_).RootFolder);
    }

    [Fact]
    public void Good_or_missing_file_reports_no_problem()
    {
        Assert.Null(AppSettings.LoadWithReport(Path_).Problem);
        new AppSettings().Save(Path_);
        Assert.Null(AppSettings.LoadWithReport(Path_).Problem);
        Assert.False(File.Exists(BadPath));
    }

    [Fact]
    public void Unreadable_file_is_reported_and_never_overwritten()
    {
        File.WriteAllText(Path_, "{ \"RootFolder\": \"D:\\\\Keep\" }");
        using var lockHandle = new FileStream(Path_, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = AppSettings.LoadWithReport(Path_);

        Assert.NotNull(result.Problem);
        Assert.Throws<IOException>(() => result.Settings.Save(Path_));
        lockHandle.Dispose();
        Assert.Contains("D:\\\\Keep", File.ReadAllText(Path_));
        Assert.False(File.Exists(BadPath));
    }

    [Fact]
    public void Save_leaves_no_temporary_files_and_replaces_the_old_file()
    {
        new AppSettings { ScanDepth = 2 }.Save(Path_);
        new AppSettings { ScanDepth = 5 }.Save(Path_);

        Assert.Equal(5, AppSettings.Load(Path_).ScanDepth);
        Assert.Equal([Path_], Directory.GetFiles(_dir));
    }

    // ---- Bug 8: entries are checked ----

    [Fact]
    public void Repository_entries_are_cleaned()
    {
        var loaded = LoadJson("""
            { "Repositories": [ "", "   ", null, "relative\\repo", "C:foo", "C:\\Work\\a\\", "c:\\work\\A", "C:\\Work\\b", "C:\\bad|name" ] }
            """);

        Assert.Equal([@"C:\Work\a", @"C:\Work\b"], loaded.Repositories);
    }

    [Fact]
    public void Null_repositories_stay_null_and_empty_stays_empty()
    {
        Assert.Null(LoadJson("{ }").Repositories);
        Assert.Null(LoadJson("{ \"Repositories\": null }").Repositories);
        Assert.Empty(LoadJson("{ \"Repositories\": [] }").Repositories!);
        Assert.Empty(LoadJson("{ \"Repositories\": [ \"\", null ] }").Repositories!);
    }

    [Fact]
    public void Custom_group_entries_are_cleaned()
    {
        var loaded = LoadJson("""
            { "CustomGroups": [ null,
              { "Name": "A", "Repositories": [ "", null, "rel", "C:\\Work\\a", "C:\\Work\\a\\" ] },
              { "Name": "a", "Repositories": [ "C:\\Work\\a", "C:\\Work\\b" ] },
              { "Name": "B", "Repositories": null } ] }
            """);

        Assert.Equal(["A", "B"], loaded.CustomGroups!.Select(g => g.Name));
        Assert.Equal([@"C:\Work\a", @"C:\Work\b"], loaded.CustomGroups![0].Repositories);
        Assert.Empty(loaded.CustomGroups![1].Repositories);
    }

    [Fact]
    public void Collapsed_group_names_drop_null_and_blank()
    {
        var loaded = LoadJson("""
            { "CollapsedFolderGroups": [ "Work", null, "", "  " ], "CollapsedCustomGroups": [ null, "Ungrouped" ] }
            """);

        Assert.Equal(["Work"], loaded.CollapsedFolderGroups);
        Assert.Equal(["Ungrouped"], loaded.CollapsedCustomGroups);
        Assert.Null(LoadJson("{ }").CollapsedFolderGroups);
    }

    [Fact]
    public void Old_group_names_with_bad_paths_do_not_crash_the_migration()
    {
        var loaded = LoadJson("""
            { "RepoGroups": { "C:\\Work\\a": "Photos", "C:\\bad|name": "Photos", "rel": "Photos" } }
            """);

        Assert.Equal([@"C:\Work\a"], loaded.CustomGroups!.Single().Repositories);
    }
}
