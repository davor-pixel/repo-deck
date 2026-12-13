namespace RepoDeck.Core.Bulk;

public enum BulkCommand
{
    /// <summary>Local status only. No network.</summary>
    Status,

    /// <summary>git fetch, then status.</summary>
    Fetch,

    /// <summary>git fetch, then a fast-forward pull of the repositories where that is clearly safe.</summary>
    Pull,
}

public enum RepoAction
{
    /// <summary>The status command: nothing was done.</summary>
    None,
    Fetched,
    Pulled,
    UpToDate,
    Skipped,
    Failed,
}

/// <summary>What happened to one repository in a bulk run.</summary>
/// <param name="Branch">Null when HEAD is detached or the status could not be read.</param>
/// <param name="Upstream">Null when there is none or the status could not be read.</param>
/// <param name="Changed">Changed files (staged, unstaged, untracked); null when the status could not be read.</param>
/// <param name="Message">The skip reason or the error text; null otherwise.</param>
public sealed record RepoOutcome(
    string Path,
    string Name,
    string? Branch,
    string? Upstream,
    int? Behind,
    int? Ahead,
    int? Changed,
    RepoAction Action,
    string? Message);
