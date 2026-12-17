using RepoDeck.Core.Tools;
namespace RepoDeck.Core.Scanning;

/// <summary>Finds Git repositories under a root folder.</summary>
public static class RepoScanner
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "obj", ".vs", ".idea", ".vscode",
    };

    /// <summary>
    /// Returns the full paths of repositories at most <paramref name="maxDepth"/> folders below
    /// <paramref name="root"/>, sorted by path. It doesn't look inside a repository it found,
    /// and it skips dependency and build folders, hidden folders and junctions.
    /// </summary>
    public static IReadOnlyList<string> FindRepositories(string root, int maxDepth = 3)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return results;
        }

        Walk(new DirectoryInfo(root), 0);
        return results.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

        void Walk(DirectoryInfo dir, int depth)
        {
            if (IsRepository(dir.FullName))
            {
                results.Add(RepoPaths.Normalize(dir.FullName));
                return;
            }

            if (depth >= maxDepth)
            {
                return;
            }

            List<DirectoryInfo> children;
            try
            {
                children = dir.EnumerateDirectories().ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                return;
            }

            foreach (var child in children)
            {
                if (SkippedFolders.Contains(child.Name) || child.Name.StartsWith('.'))
                {
                    continue;
                }

                FileAttributes attributes;
                try
                {
                    attributes = child.Attributes;
                }
                catch (IOException)
                {
                    continue;
                }

                if (attributes.HasFlag(FileAttributes.Hidden) || FileLinks.IsLink(child))
                {
                    continue;
                }

                Walk(child, depth + 1);
            }
        }
    }

    /// <summary>A folder is a repository when it has a ".git" folder, or a ".git" file (worktrees, submodules).</summary>
    public static bool IsRepository(string path)
    {
        var dotGit = Path.Combine(path, ".git");
        return Directory.Exists(dotGit) || File.Exists(dotGit);
    }

    /// <summary>The name shown for a repository: its path relative to the root, or its folder name.</summary>
    public static string DisplayName(string root, string repoPath)
    {
        var relative = Path.GetRelativePath(root, repoPath);
        return relative == "." ? new DirectoryInfo(repoPath).Name : relative;
    }
}
