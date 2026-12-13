namespace RepoDeck.Core.Scanning;

/// <summary>Path helpers for the saved list of repositories.</summary>
public static class RepoPaths
{
    /// <summary>Windows paths ignore case; elsewhere they don't.</summary>
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>A full path with no trailing separator, so the same folder always reads the same.</summary>
    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), Comparison);

    /// <summary>
    /// Names for the rows: the path below the clone folder when the repository is inside it,
    /// otherwise the folder name. Two repositories with the same name get their parent folder added.
    /// </summary>
    public static IReadOnlyDictionary<string, string> DisplayNames(string cloneFolder, IEnumerable<string> paths)
    {
        var names = new Dictionary<string, string>(Comparer);
        foreach (var path in paths)
        {
            names[path] = !string.IsNullOrWhiteSpace(cloneFolder) && Deleting.PathGuard.IsStrictlyInside(cloneFolder, path)
                ? Path.GetRelativePath(cloneFolder, path)
                : FolderName(path);
        }

        foreach (var group in names.GroupBy(n => n.Value, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            foreach (var (path, name) in group)
            {
                var parent = Path.GetDirectoryName(path);
                var parentName = string.IsNullOrEmpty(parent) ? path : FolderName(parent);
                names[path] = $"{name} ({parentName})";
            }
        }

        return names;
    }

    private static string FolderName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}
