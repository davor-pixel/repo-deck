namespace RepoDeck.Core.Git;

public enum PullDecisionKind
{
    /// <summary>Not behind the upstream (or there is no upstream to be behind), so there is nothing to pull.</summary>
    NothingToPull,

    /// <summary>Behind, nothing uncommitted, no local commits: a fast-forward pull is clearly safe.</summary>
    Pull,

    /// <summary>Behind, but pulling is not clearly safe. <see cref="PullDecision.Reason"/> says why.</summary>
    Skip,
}

/// <param name="Kind">What to do.</param>
/// <param name="Reason">
/// Why it is skipped, as a short lower-case sentence that ends with a full stop. Also set for
/// <see cref="PullDecisionKind.NothingToPull"/> when the branch has no upstream to compare with
/// (detached HEAD, not published, remote branch gone); null when the branch is simply up to date.
/// </param>
public sealed record PullDecision(PullDecisionKind Kind, string? Reason = null);

/// <summary>
/// The one rule behind "Pull all" in the window and "repodeck-cli pull": pull only when the branch is
/// behind its upstream, nothing is uncommitted, and there are no local commits. Everything else is
/// left alone. It judges a status read after a fetch; it runs no git command itself.
/// </summary>
public static class PullSafety
{
    public const string NoUpstreamReason = "not on a branch with an upstream.";
    public const string LocalCommitsReason = "you have local commits too. Pull it on its own.";

    public const string NotTrackedReason = "this clone doesn't follow the branch on the remote, so it can't tell what is new. Pull it on its own.";

    public static string UncommittedReason(int changedFiles) =>
        $"{changedFiles} uncommitted {(changedFiles == 1 ? "change" : "changes")}.";

    public static PullDecision Evaluate(RepoStatus status)
    {
        if (status.UpstreamNotTracked)
        {
            return new PullDecision(PullDecisionKind.Skip, NotTrackedReason);
        }

        var hasNoUpstream = status.IsDetached || !status.HasUpstream || status.UpstreamGone;
        if ((status.Behind ?? 0) == 0)
        {
            return new PullDecision(PullDecisionKind.NothingToPull, hasNoUpstream ? NoUpstreamReason : null);
        }

        if (hasNoUpstream)
        {
            return new PullDecision(PullDecisionKind.Skip, NoUpstreamReason);
        }

        if (status.ChangedFiles > 0)
        {
            return new PullDecision(PullDecisionKind.Skip, UncommittedReason(status.ChangedFiles));
        }

        if ((status.Ahead ?? 0) > 0)
        {
            return new PullDecision(PullDecisionKind.Skip, LocalCommitsReason);
        }

        return new PullDecision(PullDecisionKind.Pull);
    }
}
