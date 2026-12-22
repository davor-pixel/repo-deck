using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using RepoDeck.Core.Tools;

namespace RepoDeck;

/// <summary>Opens a repository folder in Explorer, a terminal or VS Code.</summary>
public static class Launcher
{
    private static readonly string? WindowsTerminal = ToolFinder.FindOnPath("wt", [".exe"]);
    private static readonly string? VsCode = ToolFinder.FindOnPath("code", [".cmd", ".exe"]);
    private static readonly string? VsCodeExe = VsCode is null ? null : VsCodeCommand.FindEditorExe(VsCode);

    public static bool HasVsCode => VsCode is not null;

    // Explorer splits its arguments at commas unless they are in quotes, and ArgumentList only adds quotes
    // when there is a space. A Windows path can't contain a quote itself.
    public static void OpenExplorer(string folder) =>
        Start(new ProcessStartInfo("explorer.exe") { Arguments = $"\"{folder}\"", UseShellExecute = false });

    public static void OpenTerminal(string folder)
    {
        if (WindowsTerminal is not null)
        {
            Start(new ProcessStartInfo(WindowsTerminal) { ArgumentList = { "-d", folder }, UseShellExecute = false });
        }
        else
        {
            Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = folder, UseShellExecute = true });
        }
    }

    public static void OpenVsCode(string folder)
    {
        if (VsCode is null)
        {
            throw new InvalidOperationException("VS Code's 'code' command isn't on PATH.");
        }

        // Prefer Code.exe: the "code" command is a batch file, and cmd.exe would act on characters such as
        // & in the folder name. Without Code.exe, only a folder name that cmd.exe passes through unchanged is used.
        if (VsCodeExe is not null)
        {
            Start(new ProcessStartInfo(VsCodeExe) { ArgumentList = { folder }, UseShellExecute = false });
            return;
        }

        if (!VsCodeCommand.IsSafeForBatchFile(folder))
        {
            throw new InvalidOperationException(
                "RepoDeck can't open this folder in VS Code safely, because its path contains a character such as & or %. "
                + "Open the folder from VS Code instead.");
        }

        // code.cmd is a batch file; run it hidden so no extra console window flashes up.
        Start(new ProcessStartInfo(VsCode) { ArgumentList = { folder }, UseShellExecute = false, CreateNoWindow = true });
    }

    /// <summary>Opens a web address in the default browser.</summary>
    public static void OpenInBrowser(string url) => Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private static void Start(ProcessStartInfo info)
    {
        try
        {
            using var _ = Process.Start(info);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"Couldn't start {(info.UseShellExecute && info.FileName.Contains("://", StringComparison.Ordinal) ? "the browser" : Path.GetFileName(info.FileName))}: {ex.Message}", ex);
        }
    }
}
