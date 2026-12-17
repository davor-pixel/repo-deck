namespace RepoDeck.Core.Tools;

/// <summary>Tells real folder links apart from other special folders.</summary>
public static class FileLinks
{
    /// <summary>
    /// True for a symbolic link or a junction: a folder that points somewhere else, so RepoDeck
    /// must not walk into it or delete through it. OneDrive folders are not links: Files On-Demand
    /// marks them with a cloud flag of the same family, but they hold their own files.
    /// When the folder can't be read, this answers true, so callers stay on the safe side.
    /// </summary>
    public static bool IsLink(FileSystemInfo entry)
    {
        try
        {
            return entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
