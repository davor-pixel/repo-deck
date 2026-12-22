using RepoDeck.Core.Git;
using RepoDeck.Core.Scanning;

namespace RepoDeck.Core.Bulk;

/// <summary>
/// Runs status, fetch or pull over a list of repositories, a few at a time, and reports one
/// <see cref="RepoOutcome"/> per repository in the order given. A repository that fails never stops the others.
/// It changes nothing but what git itself changes: fetch updates remote-tracking branches, and pull
/// fast-forwards only the repositories <see cref="PullSafety"/> accepts.
/// </summary>
public sealed class BulkRunner(GitService git, int maxParallel = BulkRunner.DefaultParallelism)
{
    /// <summary>The same limit the window uses for Fetch all.</summary>
    public const int DefaultParallelism = 4;

    private readonly int _maxParallel = Math.Max(1, maxParallel);

    /// <param name="cloneFolder">Used only to make the display names, as the window does.</param>
    /// <exception cref="OperationCanceledException">When <paramref name="ct"/> is cancelled.</exception>
    public async Task<IReadOnlyList<RepoOutcome>> RunAsync(BulkCommand command, IReadOnlyList<string> repoPaths,
        string cloneFolder, CancellationToken ct = default)
    {
        var names = RepoPaths.DisplayNames(cloneFolder, repoPaths);
        using var gate = new SemaphoreSlim(_maxParallel);
        var tasks = repoPaths.Select(async path =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var name = names.TryGetValue(path, out var n) ? n : path;
                return await RunOneAsync(command, path, name, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<RepoOutcome> RunOneAsync(BulkCommand command, string path, string name, CancellationToken ct)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return Failed(path, name, "This folder no longer exists.");
            }

            var dotGit = Path.Combine(path, ".git");
            if (!Directory.Exists(dotGit) && !File.Exists(dotGit))
            {
                return Failed(path, name, "This folder is not a git repository.");
            }

            if (command == BulkCommand.Status)
            {
                return From(path, name, await git.GetStatusAsync(path, ct).ConfigureAwait(false), RepoAction.None, null);
            }

            var fetch = await git.FetchAsync(path, ct).ConfigureAwait(false);
            if (!fetch.Success)
            {
                return await FailedWithStatusAsync(path, name, fetch.Summary, ct).ConfigureAwait(false);
            }

            var status = await git.GetStatusAsync(path, ct).ConfigureAwait(false);
            if (command == BulkCommand.Fetch)
            {
                return From(path, name, status, RepoAction.Fetched, fetch.Note);
            }

            var decision = PullSafety.Evaluate(status);
            switch (decision.Kind)
            {
                case PullDecisionKind.NothingToPull when decision.Reason is null:
                    return From(path, name, status, RepoAction.UpToDate, fetch.Note);
                case PullDecisionKind.NothingToPull:
                case PullDecisionKind.Skip:
                    return From(path, name, status, RepoAction.Skipped, Capitalise(decision.Reason!));
            }

            var pull = await git.PullAsync(path, ct).ConfigureAwait(false);
            if (!pull.Success)
            {
                return await FailedWithStatusAsync(path, name, pull.Summary, ct).ConfigureAwait(false);
            }

            var after = await git.GetStatusAsync(path, ct).ConfigureAwait(false);
            return From(path, name, after, RepoAction.Pulled, pull.Note ?? fetch.Note);
        }
        catch (GitException ex)
        {
            return Failed(path, name, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(path, name, ex.Message);
        }
    }

    /// <summary>A failure that still shows what the repository looks like, when that can be read.</summary>
    private async Task<RepoOutcome> FailedWithStatusAsync(string path, string name, string message, CancellationToken ct)
    {
        try
        {
            var status = await git.GetStatusAsync(path, ct).ConfigureAwait(false);
            return From(path, name, status, RepoAction.Failed, message);
        }
        catch (GitException)
        {
            return Failed(path, name, message);
        }
    }

    private static RepoOutcome From(string path, string name, RepoStatus s, RepoAction action, string? message) =>
        new(path, name, s.Branch, s.Upstream, s.Behind, s.Ahead, s.ChangedFiles, action, message);

    private static RepoOutcome Failed(string path, string name, string message) =>
        new(path, name, null, null, null, null, null, RepoAction.Failed, message);

    private static string Capitalise(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
