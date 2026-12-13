namespace RepoDeck.Core.Git;

public static class CloneTarget
{
    /// <summary>
    /// The folder name git itself would pick for a clone URL:
    /// "https://github.com/me/repo-deck.git" and "git@github.com:me/repo-deck.git" both give "repo-deck".
    /// Returns an empty string when the URL has no usable name.
    /// </summary>
    public static string FolderNameFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        var trimmed = url.Trim().TrimEnd('/', '\\');
        if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].TrimEnd('/', '\\');
        }

        var cut = trimmed.LastIndexOfAny(['/', '\\', ':']);
        var name = cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
        return IsValidFolderName(name) ? name : string.Empty;
    }

    /// <summary>A single folder name: no path separators, no characters Windows forbids, not "." or "..".</summary>
    public static bool IsValidFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            return false;
        }

        // The Windows set, so names checked on any OS are safe on Windows.
        char[] invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
        return name.IndexOfAny(invalid) < 0
            && !name.Any(char.IsControl)
            && !name.EndsWith(' ')
            && !name.EndsWith('.');
    }
}
