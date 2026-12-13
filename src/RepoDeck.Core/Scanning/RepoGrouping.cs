namespace RepoDeck.Core.Scanning;

/// <summary>Folder groups and the names used for groups.</summary>
public static class RepoGrouping
{
    /// <summary>Used when a repository sits at the top of a drive and has no parent folder name.</summary>
    public const string FallbackGroup = "Other";

    /// <summary>The section in My groups for repositories that aren't in any of your groups.</summary>
    public const string UngroupedName = "Ungrouped";

    /// <summary>Group names are compared without case, so "Work" and "work" are one group.</summary>
    public static StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>The group a repository is in in the By folder view: the name of its parent folder.</summary>
    public static string DefaultGroup(string repoPath)
    {
        var path = RepoPaths.Normalize(repoPath);
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent))
        {
            return FallbackGroup;
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(parent));
        return string.IsNullOrWhiteSpace(name) ? FallbackGroup : name;
    }
}
