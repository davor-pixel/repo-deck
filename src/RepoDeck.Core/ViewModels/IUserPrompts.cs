using RepoDeck.Core.Git;
using RepoDeck.Core.GitHub;

namespace RepoDeck.Core.ViewModels;

/// <summary>The few questions the app asks the user. The WPF app shows dialogs; tests answer directly.</summary>
public interface IUserPrompts
{
    /// <summary>
    /// Returns the commit message, or null when the user cancels. <paramref name="changes"/> is what Commit will
    /// commit, or null when the list couldn't be read (then only the count is known).
    /// </summary>
    string? AskCommitMessage(string repoName, int changedFiles, IReadOnlyList<ChangedFile>? changes);

    /// <summary>
    /// Asks which repository to clone and into which folder name; null when the user cancels.
    /// <paramref name="loadGitHubRepos"/> lists your GitHub repositories to pick from. Its first argument is
    /// <c>forceReload</c>: false uses the list kept in memory when there is one, true fetches a fresh list.
    /// </summary>
    CloneRequest? AskCloneDetails(string cloneFolder, Func<bool, CancellationToken, Task<GitHubListResult>> loadGitHubRepos);

    /// <summary>
    /// Shows the Find repos window. Returns the repositories the user ticked, or null when they close it.
    /// </summary>
    IReadOnlyList<string>? FindRepositories(FindReposViewModel search);

    /// <summary>
    /// Asks whether to move the local folder to the Recycle Bin, listing what would be lost.
    /// Returns true only when the user confirms.
    /// </summary>
    bool ConfirmDelete(string repoName, string repoPath, IReadOnlyList<string> warnings);

    /// <summary>
    /// Asks before Push creates a remote branch again after it was deleted on the remote
    /// (often after a merge). Returns true only when the user confirms.
    /// </summary>
    bool ConfirmPublishAgain(string repoName, string branch, string goneUpstream);

    /// <summary>Shows a message the user shouldn't miss, such as a failed clone.</summary>
    void ShowError(string message);

    /// <summary>
    /// Asks for a group name: an existing group or a new one. Returns the name, an empty string for
    /// Ungrouped (only offered when <paramref name="offerUngrouped"/> is true), or null when the user cancels.
    /// </summary>
    string? AskGroupName(string title, string current, IReadOnlyList<string> existingGroups, bool offerUngrouped);

    /// <summary>Returns the chosen folder, or null when the user cancels.</summary>
    string? PickFolder(string currentFolder, string title);
}

/// <summary>What the clone dialog returns.</summary>
public sealed record CloneRequest(string Url, string FolderName);
