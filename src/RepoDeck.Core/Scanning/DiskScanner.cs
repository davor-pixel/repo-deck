using RepoDeck.Core.Tools;
namespace RepoDeck.Core.Scanning;

public sealed record DiskScanProgress(int FoldersVisited, int Found, string CurrentFolder);

public sealed record DiskScanResult(IReadOnlyList<string> Found, int FoldersVisited, bool Cancelled);

/// <summary>
/// Looks for Git repositories across whole drives or big folders. Only runs when you ask for it,
/// because it can take a while. It skips Windows, program, app-data and dependency folders.
/// </summary>
public static class DiskScanner
{
    public const int MaxDepth = 12;

    /// <summary>Skipped wherever they appear.</summary>
    private static readonly HashSet<string> SkipAnywhere = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "obj", "AppData", "$Recycle.Bin", "System Volume Information",
        "venv", "__pycache__", "site-packages", "bower_components",
    };

    /// <summary>Skipped when they sit right at the top of a drive.</summary>
    private static readonly HashSet<string> SkipAtDriveTop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Recovery", "PerfLogs",
        "$WinREAgent", "MSOCache", "Config.Msi", "OneDriveTemp", "$SysReset", "$Windows.~BT", "$Windows.~WS",
    };

    /// <summary>The fixed drives on this PC, such as C:\ and D:\.</summary>
    public static IReadOnlyList<string> FixedDrives()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => d.RootDirectory.FullName)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static DiskScanResult Scan(IEnumerable<string> roots, IProgress<DiskScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var found = new HashSet<string>(RepoPaths.Comparer);
        var visited = 0;
        var cancelled = false;
        var stack = new Stack<(DirectoryInfo Dir, int Depth)>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            stack.Push((new DirectoryInfo(root), 0));
        }

        while (stack.Count > 0)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var (dir, depth) = stack.Pop();
            visited++;
            if (visited % 250 == 0)
            {
                progress?.Report(new DiskScanProgress(visited, found.Count, dir.FullName));
            }

            if (RepoScanner.IsRepository(dir.FullName))
            {
                found.Add(RepoPaths.Normalize(dir.FullName));
                continue;
            }

            if (depth >= MaxDepth)
            {
                continue;
            }

            var isDriveTop = dir.Parent is null;
            IEnumerable<DirectoryInfo> children;
            try
            {
                children = dir.EnumerateDirectories().ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                continue;
            }

            foreach (var child in children)
            {
                if (ShouldSkip(child, isDriveTop))
                {
                    continue;
                }

                stack.Push((child, depth + 1));
            }
        }

        progress?.Report(new DiskScanProgress(visited, found.Count, string.Empty));
        return new DiskScanResult(found.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(), visited, cancelled);
    }

    private static bool ShouldSkip(DirectoryInfo child, bool parentIsDriveTop)
    {
        var name = child.Name;
        if (name.StartsWith('.') || SkipAnywhere.Contains(name) || (parentIsDriveTop && SkipAtDriveTop.Contains(name)))
        {
            return true;
        }

        try
        {
            var attributes = child.Attributes;
            return attributes.HasFlag(FileAttributes.Hidden)
                || attributes.HasFlag(FileAttributes.System)
                || FileLinks.IsLink(child);
        }
        catch (IOException)
        {
            return true;
        }
    }
}
