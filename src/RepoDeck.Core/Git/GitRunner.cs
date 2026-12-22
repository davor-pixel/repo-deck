using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace RepoDeck.Core.Git;

public interface IGitRunner
{
    /// <param name="timeout">Overrides the runner's usual time limit for this one call.</param>
    Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args, CancellationToken cancellationToken = default, TimeSpan? timeout = null);
}

/// <summary>
/// Runs the installed git executable (git.exe on Windows), so pull and push use the
/// credentials Git for Windows already has (Git Credential Manager, SSH keys).
/// </summary>
public sealed class GitRunner : IGitRunner
{
    private readonly string _gitExecutable;
    private readonly TimeSpan _timeout;
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly string _notFoundMessage;

    /// <param name="notFoundMessage">Shown when the program can't be started. Defaults to a Git for Windows hint.</param>
    public GitRunner(string gitExecutable = "git", TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? environment = null,
        string? notFoundMessage = null)
    {
        _notFoundMessage = notFoundMessage ?? "Install Git for Windows and make sure git is on PATH.";
        _gitExecutable = gitExecutable;
        _timeout = timeout ?? TimeSpan.FromMinutes(5);
        _environment = environment ?? new Dictionary<string, string>();
    }

    public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args, CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        var limit = timeout ?? _timeout;
        var psi = new ProcessStartInfo(_gitExecutable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        // Never wait for a password typed into a console nobody can see.
        // Git Credential Manager can still show its own sign-in window.
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        // Don't take the index lock just to refresh stat info during "git status".
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        RemoveRepositoryVariables(psi.Environment);
        foreach (var (key, value) in _environment)
        {
            psi.Environment[key] = value;
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            return GitResult.Fail($"Could not start {_gitExecutable} ({ex.Message}). {_notFoundMessage}");
        }

        process.StandardInput.Close();
        var stdOutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stdErrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            cancellationToken.ThrowIfCancellationRequested();
            return GitResult.Fail($"git {args.FirstOrDefault()} took longer than {limit.TotalMinutes:0} minutes and was stopped.");
        }

        var stdOut = await stdOutTask.ConfigureAwait(false);
        var stdErr = await stdErrTask.ConfigureAwait(false);
        return new GitResult(process.ExitCode, stdOut, stdErr);
    }

    // What "git rev-parse --local-env-vars" lists, without the settings passed in by whoever started us.
    private static readonly string[] RepositoryVariables =
    [
        "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_PREFIX", "GIT_SHALLOW_FILE", "GIT_GRAFT_FILE", "GIT_CONFIG",
        "GIT_IMPLICIT_WORK_TREE", "GIT_NO_REPLACE_OBJECTS", "GIT_REPLACE_REF_BASE", "GIT_INTERNAL_SUPER_PREFIX",
        "GIT_NAMESPACE", "GIT_QUARANTINE_PATH",
    ];

    /// <summary>
    /// Git sets these for its hooks. Left in place, every command would work on the repository of the hook
    /// that started RepoDeck instead of the folder it was asked about.
    /// </summary>
    private static void RemoveRepositoryVariables(IDictionary<string, string?> environment)
    {
        foreach (var name in RepositoryVariables)
        {
            environment.Remove(name);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        catch (Win32Exception)
        {
            // Could not kill; nothing more we can do.
        }
    }
}
