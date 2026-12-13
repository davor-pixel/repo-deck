namespace RepoDeck.Core.Git;

/// <summary>The outcome of one git.exe call.</summary>
public sealed record GitResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0;

    /// <summary>For a successful call: a short text for the row to show instead of its usual "done" text.</summary>
    public string? Note { get; init; }

    public static GitResult Fail(string message) => new(-1, string.Empty, message);

    /// <summary>
    /// A short, readable message for the row: the "fatal:" / "error:" lines when there are any,
    /// otherwise the first few lines git printed. Hints are left out.
    /// </summary>
    public string Summary
    {
        get
        {
            var text = string.IsNullOrWhiteSpace(StdErr) ? StdOut : StdErr;
            var lines = text.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("hint:", StringComparison.Ordinal))
                .ToList();
            var important = lines
                .Where(l => l.StartsWith("fatal:", StringComparison.Ordinal) || l.StartsWith("error:", StringComparison.Ordinal))
                .ToList();
            var picked = important.Count > 0 ? important : lines;
            return picked.Count == 0
                ? (Success ? string.Empty : $"git exited with code {ExitCode}")
                : string.Join(" ", picked.Take(3));
        }
    }
}

/// <summary>Thrown when a read-only git query (status, branch list) fails.</summary>
public sealed class GitException(string message) : Exception(message);
