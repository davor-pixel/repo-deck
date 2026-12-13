using RepoDeck.Core.Settings;

namespace RepoDeck.Core.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "repodeck-settings", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Defaults_when_file_is_missing()
    {
        var settings = AppSettings.Load(Path.Combine(_dir, "settings.json"));

        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos");
        Assert.Equal(expected, settings.RootFolder);
        Assert.Equal(expected, AppSettings.DefaultRootFolder);
        Assert.True(Path.IsPathFullyQualified(settings.RootFolder));
        Assert.Equal(3, settings.ScanDepth);
        Assert.True(settings.AutoFetch);
    }

    [Fact]
    public void Saves_and_loads_again()
    {
        var path = Path.Combine(_dir, "settings.json");
        new AppSettings { RootFolder = @"D:\Code", ScanDepth = 2, AutoFetch = false }.Save(path);

        var loaded = AppSettings.Load(path);

        Assert.Equal(@"D:\Code", loaded.RootFolder);
        Assert.Equal(2, loaded.ScanDepth);
        Assert.False(loaded.AutoFetch);
    }

    [Fact]
    public void Broken_file_falls_back_to_defaults()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{ this is not json");

        Assert.Equal(AppSettings.DefaultRootFolder, AppSettings.Load(path).RootFolder);
    }

    [Theory]
    [InlineData("{ }")]
    [InlineData("{ \"RootFolder\": \"\" }")]
    [InlineData("{ \"RootFolder\": \"   \" }")]
    [InlineData("{ \"RootFolder\": null }")]
    public void Missing_or_blank_root_folder_gets_the_default(string json)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, json);

        Assert.Equal(AppSettings.DefaultRootFolder, AppSettings.Load(path).RootFolder);
    }

    [Fact]
    public void Saved_root_folder_is_kept()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{ \"RootFolder\": \"D:\\\\Code\\\\Mine\" }");

        Assert.Equal(@"D:\Code\Mine", AppSettings.Load(path).RootFolder);
    }
}
