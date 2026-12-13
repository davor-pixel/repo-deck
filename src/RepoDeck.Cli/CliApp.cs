using RepoDeck.Core.Bulk;
using RepoDeck.Core.Git;
using RepoDeck.Core.Scanning;
using RepoDeck.Core.Settings;

namespace RepoDeck.Cli;

/// <summary>
/// repodeck-cli: status, fetch and pull for the repositories RepoDeck lists. It only ever reads the
/// settings file and never changes the saved list.
/// </summary>
internal static class CliApp
{
    public const int ExitOk = 0;
    public const int ExitFailed = 1;
    public const int ExitUsage = 2;
    public const int ExitCancelled = 130;

    /// <summary>The git runner for scripts: never waits for anyone to type a password or click a sign-in window.</summary>
    public static IGitRunner CreateGitRunner() => new GitRunner(environment: new Dictionary<string, string>
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "never",
    });

    /// <param name="runner">Tests can pass their own; null means the real git.</param>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr,
        CancellationToken ct, IGitRunner? runner = null)
    {
        var parsed = CliArguments.Parse(args);
        if (parsed.ShowHelp)
        {
            stdout.WriteLine(CliText.Usage);
            return ExitOk;
        }

        if (parsed.ShowVersion)
        {
            stdout.WriteLine($"{CliText.ExeName} {CliText.Version}");
            return ExitOk;
        }

        if (parsed.Options is not { } options)
        {
            stderr.WriteLine($"{CliText.ExeName}: {parsed.Error}");
            stderr.WriteLine($"Try '{CliText.ExeName} --help'.");
            return ExitUsage;
        }

        List<string> repos;
        string cloneFolder;
        if (options.Repos.Count > 0)
        {
            // The saved list is not read at all when folders are given.
            cloneFolder = string.Empty;
            repos = [];
            var seen = new HashSet<string>(RepoPaths.Comparer);
            foreach (var given in options.Repos)
            {
                string full;
                try
                {
                    full = RepoPaths.Normalize(given);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    stderr.WriteLine($"{CliText.ExeName}: not a usable folder path: {given}");
                    return ExitUsage;
                }

                if (seen.Add(full))
                {
                    repos.Add(full);
                }
            }
        }
        else
        {
            var path = Path.GetFullPath(options.SettingsPath ?? AppSettings.DefaultPath);
            var (settings, error) = AppSettings.TryLoadReadOnly(path);
            if (settings is null)
            {
                stderr.WriteLine($"{CliText.ExeName}: {error}");
                stderr.WriteLine("Nothing was changed. Pass --settings <path> or --repo <path>.");
                return ExitUsage;
            }

            repos = settings.Repositories ?? [];
            cloneFolder = settings.RootFolder;
        }

        try
        {
            var bulk = new BulkRunner(new GitService(runner ?? CreateGitRunner()));
            var outcomes = await bulk.RunAsync(options.Command, repos, cloneFolder, ct).ConfigureAwait(false);
            stdout.Write(options.Json
                ? ReportFormatter.ToJson(options.Command, outcomes) + "\n"
                : ReportFormatter.ToText(options.Command, outcomes));
            stdout.Flush();
            return outcomes.Any(o => o.Action == RepoAction.Failed) ? ExitFailed : ExitOk;
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine($"{CliText.ExeName}: cancelled.");
            return ExitCancelled;
        }
    }
}
