using RepoDeck.Core.Git;
using RepoDeck.Core.Scanning;

namespace RepoDeck.Core.Deleting;

/// <summary>Moves a folder to the Recycle Bin. The WPF app uses the Windows shell; tests use a fake.</summary>
public interface IFolderRecycler
{
    /// <summary>Returns false when the user cancelled (for example at the "can't recycle" warning).</summary>
    bool Recycle(string fullPath);
}

/// <summary>
/// Removes a local repository folder, and only that. It never talks to GitHub or any remote:
/// the folder goes to the Recycle Bin, so it can be restored.
/// </summary>
public sealed class RepoRemover(Func<IEnumerable<string>> trackedRepositories, IFolderRecycler recycler)
{
    public GitResult Remove(string repoPath)
    {
        if (!trackedRepositories().Any(p => RepoPaths.Same(p, repoPath)))
        {
            return GitResult.Fail("RepoDeck only deletes repositories that are in its list.");
        }

        if (PathGuard.IsProtected(repoPath))
        {
            return GitResult.Fail($"{repoPath} is a drive or a Windows or user folder, so RepoDeck won't delete it.");
        }

        if (!RepoScanner.IsRepository(repoPath))
        {
            return GitResult.Fail($"{repoPath} isn't a Git repository, so RepoDeck won't delete it.");
        }

        if (new DirectoryInfo(repoPath).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return GitResult.Fail($"{repoPath} is a link to another folder, so RepoDeck won't delete it.");
        }

        try
        {
            if (!recycler.Recycle(Path.GetFullPath(repoPath)))
            {
                return GitResult.Fail("Delete was cancelled. Nothing was removed.");
            }
        }
        catch (Exception ex)
        {
            return GitResult.Fail($"Couldn't move the folder to the Recycle Bin: {ex.Message}");
        }

        return Directory.Exists(repoPath)
            ? GitResult.Fail("The folder is still there. Some files may be open in another program.")
            : new GitResult(0, string.Empty, string.Empty);
    }
}

public static class PathGuard
{
    /// <summary>
    /// True for a drive root, a system or user folder (Windows, Program Files, your user folder,
    /// Desktop, Documents, AppData), or any folder that holds one of them. RepoDeck never deletes these.
    /// </summary>
    public static bool IsProtected(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        var full = RepoPaths.Normalize(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || string.Equals(Path.TrimEndingDirectorySeparator(root), full, RepoPaths.Comparison))
        {
            return true;
        }

        foreach (var special in ProtectedFolders())
        {
            if (string.Equals(special, full, RepoPaths.Comparison) || IsStrictlyInside(full, special))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> ProtectedFolders() =>
        new[]
        {
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData,
        }
        .Select(Environment.GetFolderPath)
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Select(RepoPaths.Normalize);

    /// <summary>True when <paramref name="path"/> is below <paramref name="root"/> and is not the root itself.</summary>
    public static bool IsStrictlyInside(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullPath.Length > fullRoot.Length + 1
            && fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
    }
}
