namespace RepoDeck.Core.Tools;

/// <summary>Finds programs on PATH, the way a command prompt would.</summary>
public static class ToolFinder
{
    /// <summary>
    /// Returns the full path of the first file named <paramref name="name"/> plus one of
    /// <paramref name="extensions"/> (for example ".exe", ".cmd") in the PATH folders, or null.
    /// </summary>
    public static string? FindOnPath(string name, IEnumerable<string> extensions, string? pathVariable = null)
    {
        var path = pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var exts = extensions.ToList();
        if (exts.Count == 0)
        {
            exts.Add(string.Empty);
        }

        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var ext in exts)
            {
                string candidate;
                try
                {
                    candidate = Path.Combine(folder.Trim('"'), name + ext);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
