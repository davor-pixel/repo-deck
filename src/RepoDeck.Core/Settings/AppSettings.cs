using System.Text.Json;
using System.Text.Json.Serialization;
using RepoDeck.Core.Scanning;

namespace RepoDeck.Core.Settings;

public sealed class AppSettings
{
    /// <summary>
    /// The clone folder when none is saved: <c>%USERPROFILE%\source\repos</c> (the Visual Studio default).
    /// It is worked out at run time and the folder is not created until Clone needs it.
    /// </summary>
    public static string DefaultRootFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos");

    /// <summary>
    /// Where Clone puts new repositories. On the very first start RepoDeck also fills its list
    /// from the repositories it finds here.
    /// </summary>
    public string RootFolder { get; set; } = DefaultRootFolder;

    /// <summary>
    /// The repositories shown, as full paths. Null until RepoDeck has filled it the first time.
    /// </summary>
    public List<string>? Repositories { get; set; }

    /// <summary>How many folders deep the first-start scan of <see cref="RootFolder"/> looks.</summary>
    public int ScanDepth { get; set; } = 3;

    /// <summary>
    /// Show the Push button. Off unless you turn it on (off together with Commit is a pull-only RepoDeck).
    /// A value saved in the settings file wins, so an existing install keeps what it has.
    /// </summary>
    public bool ShowPush { get; set; }

    /// <summary>Show the Commit button. Off unless you turn it on; a saved value wins.</summary>
    public bool ShowCommit { get; set; }

    /// <summary>Show the Clone button in the top bar.</summary>
    public bool ShowClone { get; set; } = true;

    /// <summary>Show the Pull all button in the top bar.</summary>
    public bool ShowPullAll { get; set; } = true;

    /// <summary>Fetch every repository when the app opens and then every <see cref="AutoFetchMinutes"/> minutes.</summary>
    public bool AutoFetch { get; set; } = true;

    /// <summary>Minutes between background fetches.</summary>
    public int AutoFetchMinutes { get; set; } = 10;

    /// <summary>Show the Delete button (local folder only). Off unless you turn it on.</summary>
    public bool ShowDelete { get; set; }

    /// <summary>System follows Windows; Light and Dark stay as chosen.</summary>
    [JsonConverter(typeof(TolerantThemeConverter))]
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>How the list is shown: one flat list, grouped by parent folder, or in your own groups.</summary>
    [JsonConverter(typeof(TolerantViewConverter))]
    public RepoView View { get; set; } = RepoView.Folder;

    /// <summary>Your own groups for the My groups view, in the order shown, each with its repositories in order.</summary>
    public List<CustomGroup>? CustomGroups { get; set; }

    /// <summary>Folder groups that are closed in the By folder view.</summary>
    public List<string>? CollapsedFolderGroups { get; set; }

    /// <summary>Your groups that are closed in the My groups view. "Ungrouped" can be here too.</summary>
    public List<string>? CollapsedCustomGroups { get; set; }

    /// <summary>The window's last normal (not maximized) position and size, in WPF units. Null until saved once.</summary>
    public double? WindowLeft { get; set; }

    public double? WindowTop { get; set; }

    public double? WindowWidth { get; set; }

    public double? WindowHeight { get; set; }

    /// <summary>Whether the window was maximized when it was closed.</summary>
    public bool? WindowMaximized { get; set; }

    /// <summary>The saved window rectangle, or null when it was never saved or is incomplete.</summary>
    [JsonIgnore]
    public WindowBounds? WindowBounds => WindowLeft is { } l && WindowTop is { } t && WindowWidth is { } w && WindowHeight is { } h
        ? new WindowBounds(l, t, w, h)
        : null;

    // Read only to move settings from the first grouped version into the fields above.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? GroupRepos { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? RepoGroups { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? CollapsedGroups { get; set; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RepoDeck", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Set when the file exists but could not be read or kept aside. Save then leaves it alone.
    [JsonIgnore]
    private bool _protectFile;

    /// <summary>Loads settings, falling back to defaults when the file is missing or unusable.</summary>
    public static AppSettings Load(string path) => LoadWithReport(path).Settings;

    /// <summary>
    /// Loads settings like <see cref="Load"/> and also says what went wrong, if anything, so it can be shown once.
    /// A file that can't be parsed is kept as settings.bad.json next to it.
    /// </summary>
    public static SettingsLoadResult LoadWithReport(string path)
    {
        string json;
        try
        {
            if (!File.Exists(path))
            {
                return new SettingsLoadResult(new AppSettings(), null);
            }

            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't tell what is in the file, so never overwrite it.
            return new SettingsLoadResult(new AppSettings { _protectFile = true },
                "RepoDeck couldn't read its settings file, so it started with default settings. "
                + $"Changes won't be saved while the file can't be read: {path}");
        }

        AppSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return KeepBrokenFile(path);
        }

        settings.Normalise();
        return new SettingsLoadResult(settings, null);
    }

    /// <summary>
    /// Reads a settings file without ever writing, moving or creating anything. Returns an error text when the file is
    /// missing, can't be read or isn't valid JSON (unlike <see cref="LoadWithReport"/>, which falls back to defaults
    /// and keeps a broken file aside). For tools that only read the saved list, such as repodeck-cli.
    /// </summary>
    public static (AppSettings? Settings, string? Error) TryLoadReadOnly(string path)
    {
        string json;
        try
        {
            if (!File.Exists(path))
            {
                return (null, $"Settings file not found: {path}");
            }

            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, $"Couldn't read the settings file {path}: {ex.Message}");
        }

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (settings is null)
            {
                return (null, $"The settings file is empty or not valid: {path}");
            }

            settings.Normalise();
            return (settings, null);
        }
        catch (JsonException)
        {
            return (null, $"The settings file is not valid JSON: {path}");
        }
    }

    private void Normalise()
    {
        if (string.IsNullOrWhiteSpace(RootFolder))
        {
            RootFolder = DefaultRootFolder;
        }

        // First, because the migration adds to these groups: a hand-edited file can hold an empty entry.
        CleanCustomGroups();
        ScanDepth = Math.Clamp(ScanDepth, 1, 10);
        AutoFetchMinutes = Math.Clamp(AutoFetchMinutes, 1, 240);
        MigrateOldGrouping();
        CleanLists();
    }

    private static SettingsLoadResult KeepBrokenFile(string path)
    {
        var bad = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "settings.bad.json");
        try
        {
            File.Move(path, bad, overwrite: true);
            return new SettingsLoadResult(new AppSettings(),
                $"RepoDeck couldn't read its settings file, so it started with default settings. Your old file was kept as {bad}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(new AppSettings { _protectFile = true },
                "RepoDeck couldn't read its settings file, so it started with default settings. "
                + $"The old file couldn't be kept aside, so it is left as it is and won't be overwritten: {path}");
        }
    }

    /// <summary>The full, normalised form of a path, or null when it is blank, not a full path or invalid.</summary>
    internal static string? TryNormalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var trimmed = path.Trim();
            return trimmed.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathFullyQualified(trimmed)
                ? RepoPaths.Normalize(trimmed)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static List<string> CleanPaths(IEnumerable<string?> paths, HashSet<string> seen)
    {
        var clean = new List<string>();
        foreach (var path in paths)
        {
            var full = TryNormalize(path);
            if (full is not null && seen.Add(full))
            {
                clean.Add(full);
            }
        }

        return clean;
    }

    private static List<string> CleanNames(IEnumerable<string?> names) =>
        names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList();

    /// <summary>Checks every list read from the file. Null stays null (never filled); empty stays empty.</summary>
    internal void CleanLists()
    {
        if (Repositories is not null)
        {
            Repositories = CleanPaths(Repositories, new HashSet<string>(RepoPaths.Comparer));
        }

        if (CollapsedFolderGroups is not null)
        {
            CollapsedFolderGroups = CleanNames(CollapsedFolderGroups);
        }

        if (CollapsedCustomGroups is not null)
        {
            CollapsedCustomGroups = CleanNames(CollapsedCustomGroups);
        }

        CleanCustomGroups();
    }

    /// <summary>
    /// The first grouped version kept one switch, group names by repository and one list of closed groups.
    /// Names you picked become your own groups; the switch picks the view.
    /// </summary>
    internal void MigrateOldGrouping()
    {
        if (GroupRepos == false)
        {
            View = RepoView.Flat;
        }

        if (RepoGroups is { Count: > 0 })
        {
            var groups = CustomGroups ??= [];
            foreach (var byName in RepoGroups
                         .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                         .GroupBy(kv => kv.Value.Trim(), StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var group = groups.FirstOrDefault(g => string.Equals(g.Name, byName.Key, StringComparison.OrdinalIgnoreCase));
                if (group is null)
                {
                    group = new CustomGroup { Name = byName.Key };
                    groups.Add(group);
                }

                group.Repositories.AddRange(byName
                    .Select(kv => TryNormalize(kv.Key))
                    .OfType<string>()
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase));
            }

            if (GroupRepos != false)
            {
                View = RepoView.Custom;
            }
        }

        if (CollapsedGroups is { Count: > 0 })
        {
            CollapsedFolderGroups ??= [.. CollapsedGroups];
            CollapsedCustomGroups ??= [.. CollapsedGroups];
        }

        GroupRepos = null;
        RepoGroups = null;
        CollapsedGroups = null;
    }

    /// <summary>Drops blank names, merges groups with the same name and keeps each repository in one group only.</summary>
    internal void CleanCustomGroups()
    {
        if (CustomGroups is null)
        {
            return;
        }

        var clean = new List<CustomGroup>();
        var seen = new HashSet<string>(RepoPaths.Comparer);
        foreach (var group in CustomGroups.Where(g => g is not null && !string.IsNullOrWhiteSpace(g.Name)))
        {
            var name = group.Name.Trim();
            var target = clean.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                target = new CustomGroup { Name = name };
                clean.Add(target);
            }

            foreach (var repo in CleanPaths(group.Repositories ?? [], seen))
            {
                target.Repositories.Add(repo);
            }
        }

        CustomGroups = clean;
    }

    /// <summary>
    /// Writes the file in one piece: a temporary file in the same folder, then a replace, so a crash
    /// can't leave a half-written settings file. Throws IOException instead of overwriting a file that
    /// couldn't be read at start-up.
    /// </summary>
    public void Save(string path)
    {
        if (_protectFile && File.Exists(path))
        {
            throw new IOException("The settings file couldn't be read at start-up, so it was left as it is.");
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}

/// <summary>Settings plus, when something went wrong while loading them, a message to show the user once.</summary>
public sealed record SettingsLoadResult(AppSettings Settings, string? Problem);

/// <summary>The colour theme.</summary>
public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>How the repositories are listed.</summary>
public enum RepoView
{
    Flat,
    Folder,
    Custom,
}

/// <summary>One of your own groups.</summary>
public sealed class CustomGroup
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Full paths, in the order shown.</summary>
    public List<string> Repositories { get; set; } = [];
}

/// <summary>Reads the view by name and falls back to By folder for anything unknown.</summary>
internal sealed class TolerantViewConverter : JsonConverter<RepoView>
{
    public override RepoView Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && Enum.TryParse<RepoView>(reader.GetString(), ignoreCase: true, out var view)
            && Enum.IsDefined(view))
        {
            return view;
        }

        reader.Skip();
        return RepoView.Folder;
    }

    public override void Write(Utf8JsonWriter writer, RepoView value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>Reads the theme by name and falls back to System for anything unknown, so a typo never resets the settings.</summary>
internal sealed class TolerantThemeConverter : JsonConverter<AppTheme>
{
    public override AppTheme Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && Enum.TryParse<AppTheme>(reader.GetString(), ignoreCase: true, out var theme)
            && Enum.IsDefined(theme))
        {
            return theme;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) && Enum.IsDefined((AppTheme)number))
        {
            return (AppTheme)number;
        }

        reader.Skip();
        return AppTheme.System;
    }

    public override void Write(Utf8JsonWriter writer, AppTheme value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
