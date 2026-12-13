namespace RepoDeck.Core.Git;

/// <summary>What happened to a path since the last commit.</summary>
public enum ChangeKind
{
    Changed,
    New,
    Deleted,
    Renamed,
    Conflict,
}

/// <summary>One line of the list Commit is about to commit.</summary>
/// <param name="Kind">What happened to it.</param>
/// <param name="Path">The path inside the repository, with "/" separators. A folder git doesn't track yet ends with "/".</param>
/// <param name="OldPath">For a rename, the path it had before; otherwise null.</param>
public sealed record ChangedFile(ChangeKind Kind, string Path, string? OldPath = null)
{
    /// <summary>A short word for the kind, for a narrow column.</summary>
    public string Label => Kind switch
    {
        ChangeKind.New => "New",
        ChangeKind.Deleted => "Deleted",
        ChangeKind.Renamed => "Renamed",
        ChangeKind.Conflict => "Conflict",
        _ => "Changed",
    };

    /// <summary>The path, or "old → new" for a rename.</summary>
    public string DisplayPath => OldPath is null ? Path : $"{OldPath} → {Path}";
}

public static class ChangeListParser
{
    /// <summary>
    /// Reads the output of <c>git status --porcelain=v1 -z --untracked-files=normal</c>: entries end with a NUL,
    /// each is "XY path", and a rename or copy is followed by one more NUL-ended entry, its old path.
    /// There is one entry per path, the same as the Changed count.
    /// </summary>
    public static IReadOnlyList<ChangedFile> Parse(string porcelainV1ZOutput)
    {
        var parts = porcelainV1ZOutput.Split('\0');
        var files = new List<ChangedFile>();
        for (var i = 0; i < parts.Length; i++)
        {
            var entry = parts[i];
            if (entry.Length < 4 || entry[2] != ' ')
            {
                continue;
            }

            char x = entry[0], y = entry[1];
            var path = entry[3..];
            if (x == '!' && y == '!')
            {
                continue; // ignored; never counted
            }

            if (IsConflict(x, y))
            {
                files.Add(new ChangedFile(ChangeKind.Conflict, path));
            }
            else if (x == '?')
            {
                files.Add(new ChangedFile(ChangeKind.New, path));
            }
            else if (x is 'R' or 'C' || y is 'R' or 'C')
            {
                var old = i + 1 < parts.Length && parts[i + 1].Length > 0 ? parts[++i] : null;
                files.Add(new ChangedFile(ChangeKind.Renamed, path, old));
            }
            else if (x == 'D' || y == 'D')
            {
                files.Add(new ChangedFile(ChangeKind.Deleted, path));
            }
            else if (x == 'A' || y == 'A')
            {
                files.Add(new ChangedFile(ChangeKind.New, path));
            }
            else
            {
                files.Add(new ChangedFile(ChangeKind.Changed, path));
            }
        }

        return files;
    }

    // The same pairs git reports as unmerged ("u" lines in porcelain v2).
    private static bool IsConflict(char x, char y) =>
        x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D');
}
