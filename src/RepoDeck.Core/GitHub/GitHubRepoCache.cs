namespace RepoDeck.Core.GitHub;

/// <summary>
/// Keeps the last successful GitHub list in memory while the app runs, so opening Clone again is instant.
/// It is never written to disk: private repository names stay out of files.
/// </summary>
public sealed class GitHubRepoCache(Func<CancellationToken, Task<GitHubListResult>> load)
{
    private GitHubListResult? _last;

    /// <summary>
    /// The cached list, or a fresh one when there is none or <paramref name="forceReload"/> is set.
    /// A failed load is never cached. A failed reload returns the old list together with the problem.
    /// </summary>
    public async Task<GitHubListResult> GetAsync(bool forceReload, CancellationToken cancellationToken = default)
    {
        if (_last is not null && !forceReload)
        {
            return _last;
        }

        var fresh = await load(cancellationToken).ConfigureAwait(false);
        if (fresh.Problem is null)
        {
            _last = fresh;
            return fresh;
        }

        return _last is null ? fresh : _last with { Problem = fresh.Problem };
    }
}
