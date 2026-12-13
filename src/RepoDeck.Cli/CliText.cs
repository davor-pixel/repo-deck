using System.Reflection;

namespace RepoDeck.Cli;

internal static class CliText
{
    public const string ExeName = "repodeck-cli";

    public static string Version
    {
        get
        {
            var info = typeof(CliText).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(CliText).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
    }

    public const string Usage = """
        Usage: repodeck-cli <command> [options]

        Commands:
          status   Local status of every repository. No network.
          fetch    git fetch every repository, then report status.
          pull     Fetch every repository, then pull only those where that is clearly safe
                   (behind the upstream, nothing uncommitted, no local commits).
                   Everything else is skipped with a reason.

        Options:
          --json               Print one JSON object instead of text.
          --settings <path>    RepoDeck settings file (default: %APPDATA%\RepoDeck\settings.json).
          --repo <path>        Use this folder instead of the saved list. Repeat for more folders.
          -h, --help           Show this help.
          --version            Show the version.

        Exit codes: 0 done and nothing failed, 1 at least one repository failed, 2 usage or settings error, 130 cancelled.
        """;
}
