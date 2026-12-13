namespace RepoDeck.Core.Git;

public enum BranchKind
{
    Local,
    Remote,
    /// <summary>A placeholder row shown while HEAD is detached.</summary>
    Detached,
}

/// <summary>One entry in a row's branch dropdown.</summary>
/// <param name="DisplayName">What the dropdown shows, e.g. "main" or "origin/feature".</param>
/// <param name="LocalName">The local branch this entry switches to.</param>
/// <param name="Remote">For remote branches, the remote's name (e.g. "origin").</param>
public sealed record BranchOption(string DisplayName, string LocalName, string? Remote, BranchKind Kind)
{
    public static BranchOption DetachedPlaceholder { get; } = new("(detached HEAD)", string.Empty, null, BranchKind.Detached);

    public override string ToString() => DisplayName;
}

public static class BranchParser
{
    /// <summary>
    /// Builds the dropdown list from full ref names ("refs/heads/main", "refs/remotes/origin/main").
    /// Local branches come first. A remote branch is listed only when no local branch has the same name,
    /// because picking it creates that local branch.
    /// </summary>
    public static IReadOnlyList<BranchOption> Parse(IEnumerable<string> refNames, IEnumerable<string> remotes)
    {
        var refs = refNames.Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var remoteNames = remotes.Select(r => r.Trim()).Where(r => r.Length > 0)
            .OrderByDescending(r => r.Length).ToList();

        const string headsPrefix = "refs/heads/";
        const string remotesPrefix = "refs/remotes/";

        var locals = refs.Where(r => r.StartsWith(headsPrefix, StringComparison.Ordinal))
            .Select(r => r[headsPrefix.Length..])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var localSet = new HashSet<string>(locals, StringComparer.Ordinal);

        var remoteOptions = new List<BranchOption>();
        foreach (var r in refs.Where(r => r.StartsWith(remotesPrefix, StringComparison.Ordinal)))
        {
            var rest = r[remotesPrefix.Length..];
            if (rest == "HEAD" || rest.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                continue;
            }

            var remote = remoteNames.FirstOrDefault(rn => rest.StartsWith(rn + "/", StringComparison.Ordinal));
            if (remote is null)
            {
                var slash = rest.IndexOf('/');
                if (slash <= 0) continue;
                remote = rest[..slash];
            }

            var branch = rest[(remote.Length + 1)..];
            if (branch.Length == 0 || localSet.Contains(branch))
            {
                continue;
            }

            remoteOptions.Add(new BranchOption(rest, branch, remote, BranchKind.Remote));
        }

        return locals.Select(n => new BranchOption(n, n, null, BranchKind.Local))
            .Concat(remoteOptions.OrderBy(o => o.DisplayName, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }
}
