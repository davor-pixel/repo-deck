namespace RepoDeck.Core.Git;

/// <summary>What "git status --porcelain=v2 --branch" says about a repository.</summary>
/// <param name="Branch">Current branch name, or null when HEAD is detached.</param>
/// <param name="Upstream">Upstream branch such as "origin/main", or null when none is set.</param>
/// <param name="Ahead">Commits on the local branch that the upstream doesn't have; null when unknown.</param>
/// <param name="Behind">Commits on the upstream that the local branch doesn't have; null when unknown.</param>
/// <param name="ChangedFiles">Staged, unstaged and untracked files together.</param>
/// <param name="Conflicts">Files with unresolved merge conflicts.</param>
public sealed record RepoStatus(string? Branch, string? Upstream, int? Ahead, int? Behind, int ChangedFiles, int Conflicts)
{
    public bool IsDetached => Branch is null;
    public bool HasUpstream => Upstream is not null;

    /// <summary>The branch has no commits yet (for example a fresh clone of an empty repository).</summary>
    public bool IsUnborn { get; init; }

    /// <summary>
    /// An upstream is configured but its remote branch no longer exists. A branch with no commits
    /// yet is never "gone": its remote branch may simply not exist yet.
    /// </summary>
    public bool UpstreamGone => Upstream is not null && Ahead is null && !IsUnborn && !UpstreamNotTracked;

    /// <summary>
    /// The branch is on the remote, but this clone only follows some of the remote's branches (made with
    /// --single-branch or --depth) and this isn't one of them, so git can't say how far behind it is.
    /// </summary>
    public bool UpstreamNotTracked { get; init; }
}

public static class StatusParser
{
    public static RepoStatus Parse(string porcelainV2Output)
    {
        string? branch = null;
        string? upstream = null;
        int? ahead = null;
        int? behind = null;
        var unborn = false;
        var changed = 0;
        var conflicts = 0;

        foreach (var rawLine in porcelainV2Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line == "# branch.oid (initial)")
            {
                unborn = true;
            }
            else if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                var head = line["# branch.head ".Length..];
                branch = head == "(detached)" ? null : head;
            }
            else if (line.StartsWith("# branch.upstream ", StringComparison.Ordinal))
            {
                upstream = line["# branch.upstream ".Length..];
            }
            else if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                // "# branch.ab +2 -5"
                foreach (var part in line["# branch.ab ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part.Length > 1 && int.TryParse(part.AsSpan(1), out var n))
                    {
                        if (part[0] == '+') ahead = n;
                        else if (part[0] == '-') behind = n;
                    }
                }
            }
            else if (line.StartsWith("1 ", StringComparison.Ordinal)
                  || line.StartsWith("2 ", StringComparison.Ordinal)
                  || line.StartsWith("? ", StringComparison.Ordinal))
            {
                changed++;
            }
            else if (line.StartsWith("u ", StringComparison.Ordinal))
            {
                changed++;
                conflicts++;
            }
            // "! " lines are ignored files and are not counted.
        }

        return new RepoStatus(branch, upstream, ahead, behind, changed, conflicts) { IsUnborn = unborn };
    }
}
