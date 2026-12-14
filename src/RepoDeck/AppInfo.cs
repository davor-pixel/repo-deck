using System.Reflection;

namespace RepoDeck;

/// <summary>The version shown in the settings menu, and where the project lives.</summary>
public static class AppInfo
{
    public const string ProjectUrl = "https://github.com/davor-pixel/repo-deck";

    public static string Version { get; } = ReadVersion();

    /// <summary>The settings menu entry, such as "RepoDeck 0.2.0".</summary>
    public static string VersionText => $"RepoDeck {Version}";

    /// <summary>Opens the bug form with the version already filled in. Nothing else is sent.</summary>
    public static string ReportProblemUrl =>
        $"{ProjectUrl}/issues/new?template=bug.yml&repodeck-version={Uri.EscapeDataString(Version)}";

    private static string ReadVersion()
    {
        var assembly = typeof(AppInfo).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var plus = info.IndexOf('+');
        return plus > 0 ? info[..plus] : info;
    }
}
