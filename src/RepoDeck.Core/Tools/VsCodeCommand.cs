namespace RepoDeck.Core.Tools;

/// <summary>
/// Works out how to open a folder in VS Code without a command prompt reading the folder name.
/// The "code" command on PATH is a batch file (code.cmd). Windows runs batch files through cmd.exe,
/// which treats characters such as &amp; in an unquoted argument as "run another command", so a folder
/// named "tool&amp;calc" would start calc. Starting VS Code's own Code.exe avoids cmd.exe altogether.
/// </summary>
public static class VsCodeCommand
{
    // Characters cmd.exe acts on in a batch file's arguments. Windows paths can't contain < > | or ",
    // but they are listed anyway; % and ! expand variables even inside quotes.
    private static readonly char[] BatchSpecial = ['&', '^', '%', '!', '|', '<', '>', '"'];

    /// <summary>
    /// The program to start for <paramref name="codeOnPath"/> (the "code" found on PATH):
    /// itself when it is an .exe, otherwise Code.exe from the VS Code folder (the batch file sits in
    /// its "bin" folder). Null when there is no such Code.exe.
    /// </summary>
    public static string? FindEditorExe(string codeOnPath)
    {
        if (codeOnPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return codeOnPath;
        }

        var bin = Path.GetDirectoryName(codeOnPath);
        var install = bin is null ? null : Path.GetDirectoryName(bin);
        if (install is null)
        {
            return null;
        }

        var exe = Path.Combine(install, "Code.exe");
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>True when <paramref name="argument"/> reaches a batch file unchanged and can't run anything.</summary>
    public static bool IsSafeForBatchFile(string argument) => argument.IndexOfAny(BatchSpecial) < 0;
}
