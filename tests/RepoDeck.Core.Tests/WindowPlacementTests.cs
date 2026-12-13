using System.Text.Json;
using RepoDeck.Core.Settings;

namespace RepoDeck.Core.Tests;

public sealed class WindowPlacementTests : IDisposable
{
    private static readonly WindowBounds Primary = new(0, 0, 1920, 1040);
    private static readonly WindowBounds Right = new(1920, 0, 1280, 984);
    private static readonly WindowBounds LeftOfPrimary = new(-1280, 0, 1280, 984);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "repodeck-placement", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static WindowBounds? Resolve(WindowBounds? saved, params WindowBounds[] areas) =>
        WindowPlacement.Resolve(saved, areas, 860, 360);

    [Fact]
    public void Fully_visible_is_kept_as_saved()
    {
        var saved = new WindowBounds(100, 80, 1240, 720);
        Assert.Equal(saved, Resolve(saved, Primary));
    }

    [Fact]
    public void Exactly_filling_the_work_area_is_kept()
    {
        Assert.Equal(Primary, Resolve(Primary, Primary));
    }

    [Theory]
    [InlineData(-300, 80, 0, 80)]      // off the left edge
    [InlineData(900, 80, 680, 80)]     // off the right edge (1920 - 1240)
    [InlineData(100, -200, 100, 0)]    // above the top
    [InlineData(100, 500, 100, 320)]   // below the bottom (1040 - 720)
    public void Partly_off_an_edge_is_moved_into_view(double left, double top, double expectedLeft, double expectedTop)
    {
        var result = Resolve(new WindowBounds(left, top, 1240, 720), Primary);
        Assert.Equal(new WindowBounds(expectedLeft, expectedTop, 1240, 720), result);
    }

    [Fact]
    public void Partly_off_a_corner_is_moved_into_view()
    {
        var result = Resolve(new WindowBounds(1500, 800, 1240, 720), Primary);
        Assert.Equal(new WindowBounds(680, 320, 1240, 720), result);
    }

    [Fact]
    public void Only_a_sliver_visible_falls_back_to_default()
    {
        Assert.Null(Resolve(new WindowBounds(-1200, 80, 1240, 720), Primary));   // 40 wide
        Assert.Null(Resolve(new WindowBounds(100, 1000, 1240, 720), Primary));   // 40 high
    }

    [Fact]
    public void Entirely_off_screen_falls_back_to_default()
    {
        Assert.Null(Resolve(new WindowBounds(5000, 5000, 1240, 720), Primary));
        Assert.Null(Resolve(new WindowBounds(-3000, 0, 1240, 720), Primary));
    }

    [Fact]
    public void Second_monitor_gone_falls_back_to_default()
    {
        var onSecond = new WindowBounds(1960, 100, 1240, 720);
        Assert.Equal(onSecond, Resolve(onSecond, Primary, Right));
        Assert.Null(Resolve(onSecond, Primary));
    }

    [Fact]
    public void Second_monitor_gone_but_partly_on_primary_is_moved_onto_it()
    {
        var result = Resolve(new WindowBounds(1500, 100, 1240, 720), Primary);
        Assert.Equal(new WindowBounds(680, 100, 1240, 720), result);
    }

    [Fact]
    public void Negative_coordinates_on_a_monitor_left_of_primary_are_valid()
    {
        var saved = new WindowBounds(-1200, 50, 1000, 600);
        Assert.Equal(saved, Resolve(saved, LeftOfPrimary, Primary));
        Assert.Null(Resolve(saved, Primary));
    }

    [Fact]
    public void Window_spanning_two_monitors_is_kept()
    {
        var saved = new WindowBounds(1200, 100, 1440, 720);
        Assert.Equal(saved, Resolve(saved, Primary, Right));
    }

    [Fact]
    public void Window_larger_than_a_smaller_work_area_is_shrunk_to_fit()
    {
        var small = new WindowBounds(0, 0, 1366, 728);
        var result = Resolve(new WindowBounds(100, 100, 1800, 1000), small);
        Assert.Equal(new WindowBounds(0, 0, 1366, 728), result);
    }

    [Fact]
    public void Work_area_smaller_than_minimum_size_never_shrinks_below_the_minimum()
    {
        var tiny = new WindowBounds(0, 0, 800, 300);
        var result = Resolve(new WindowBounds(0, 0, 900, 400), tiny);
        Assert.Equal(860, result!.Value.Width);
        Assert.Equal(360, result.Value.Height);
        Assert.Equal(0, result.Value.Left);
        Assert.Equal(0, result.Value.Top);
    }

    [Theory]
    [InlineData(859, 720)]
    [InlineData(1240, 359)]
    [InlineData(100, 100)]
    [InlineData(0, 0)]
    [InlineData(-1240, 720)]
    [InlineData(1240, -720)]
    public void Smaller_than_minimum_or_nonsense_size_falls_back_to_default(double width, double height)
    {
        Assert.Null(Resolve(new WindowBounds(100, 100, width, height), Primary));
    }

    [Fact]
    public void Exactly_the_minimum_size_is_accepted()
    {
        var saved = new WindowBounds(10, 10, 860, 360);
        Assert.Equal(saved, Resolve(saved, Primary));
    }

    [Theory]
    [InlineData(double.NaN, 0, 1240, 720)]
    [InlineData(0, double.NaN, 1240, 720)]
    [InlineData(0, 0, double.NaN, 720)]
    [InlineData(0, 0, 1240, double.NaN)]
    [InlineData(double.PositiveInfinity, 0, 1240, 720)]
    [InlineData(0, 0, double.PositiveInfinity, 720)]
    [InlineData(0, double.NegativeInfinity, 1240, 720)]
    public void Not_a_number_or_infinite_falls_back_to_default(double l, double t, double w, double h)
    {
        Assert.Null(Resolve(new WindowBounds(l, t, w, h), Primary));
    }

    [Fact]
    public void Nothing_saved_or_no_monitors_falls_back_to_default()
    {
        Assert.Null(Resolve(null, Primary));
        Assert.Null(Resolve(new WindowBounds(0, 0, 1240, 720)));
        Assert.Null(Resolve(new WindowBounds(0, 0, 1240, 720), new WindowBounds(0, 0, 0, 0), new WindowBounds(double.NaN, 0, 10, 10)));
    }

    [Fact]
    public void Broken_work_area_is_ignored_when_another_is_fine()
    {
        var saved = new WindowBounds(100, 100, 1240, 720);
        Assert.Equal(saved, Resolve(saved, new WindowBounds(0, 0, 0, 0), Primary));
    }

    // ---- settings file ----

    private string FilePath => Path.Combine(_dir, "settings.json");

    [Fact]
    public void Settings_file_without_window_fields_loads_with_no_bounds()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ \"Theme\": \"Dark\" }");

        var settings = AppSettings.Load(FilePath);

        Assert.Null(settings.WindowBounds);
        Assert.Null(settings.WindowMaximized);
        Assert.Equal(AppTheme.Dark, settings.Theme);
    }

    [Fact]
    public void Window_fields_round_trip()
    {
        var settings = new AppSettings { WindowLeft = -1200.5, WindowTop = 40, WindowWidth = 1000, WindowHeight = 600, WindowMaximized = true };
        settings.Save(FilePath);

        var loaded = AppSettings.Load(FilePath);

        Assert.Equal(new WindowBounds(-1200.5, 40, 1000, 600), loaded.WindowBounds);
        Assert.True(loaded.WindowMaximized);
    }

    [Fact]
    public void Incomplete_window_fields_give_no_bounds()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ \"WindowLeft\": 10, \"WindowTop\": 10, \"WindowWidth\": 900 }");

        Assert.Null(AppSettings.Load(FilePath).WindowBounds);
    }

    [Fact]
    public void Saved_file_keeps_the_other_settings_readable_by_an_older_build()
    {
        // An older build has no window fields; System.Text.Json skips unknown properties by default.
        var settings = new AppSettings { WindowLeft = 1, WindowTop = 2, WindowWidth = 900, WindowHeight = 500, WindowMaximized = false };
        settings.Save(FilePath);

        var old = JsonSerializer.Deserialize<OldSettings>(File.ReadAllText(FilePath));

        Assert.NotNull(old);
        Assert.Equal(3, old.ScanDepth);
    }

    private sealed class OldSettings
    {
        public int ScanDepth { get; set; }
    }
}
