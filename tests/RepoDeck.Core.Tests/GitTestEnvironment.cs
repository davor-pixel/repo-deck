using System.Runtime.CompilerServices;

namespace RepoDeck.Core.Tests;

/// <summary>
/// Gives every git process the tests start (and the ones RepoDeck itself starts) the same clean
/// configuration, so the tests don't depend on this PC's global git settings: a fresh CI runner has
/// no identity, and a developer PC may have a different default branch, line-ending or signing setup.
/// </summary>
internal static class GitTestEnvironment
{
    [ModuleInitializer]
    internal static void Init()
    {
        var folder = Path.Combine(Path.GetTempPath(), "repodeck-tests");
        Directory.CreateDirectory(folder);
        var config = Path.Combine(folder, $"gitconfig-{Environment.ProcessId}");
        File.WriteAllText(config, string.Join('\n',
            "[user]",
            "\tname = RepoDeck Test",
            "\temail = test@example.invalid",
            "[init]",
            "\tdefaultBranch = main",
            "[core]",
            "\tautocrlf = false",
            "\tlongpaths = true",
            "[commit]",
            "\tgpgsign = false",
            "[protocol \"file\"]",
            "\tallow = always",
            string.Empty));

        // Use only this file: no user-level (~/.gitconfig) and no system-level settings.
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        Environment.SetEnvironmentVariable("GIT_TERMINAL_PROMPT", "0");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                File.Delete(config);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        };
    }
}
