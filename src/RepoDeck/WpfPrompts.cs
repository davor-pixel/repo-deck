using System.IO;
using System.Windows;
using Microsoft.Win32;
using RepoDeck.Core.Git;
using RepoDeck.Core.GitHub;
using RepoDeck.Core.ViewModels;

namespace RepoDeck;

/// <summary>Shows RepoDeck's dialogs: commit message, clone, find repos, delete and the folder picker.</summary>
public sealed class WpfPrompts(Window owner) : IUserPrompts
{
    public string? AskCommitMessage(string repoName, int changedFiles, IReadOnlyList<ChangedFile>? changes)
    {
        var dialog = new CommitDialog(repoName, changedFiles, changes) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.CommitMessage : null;
    }

    public CloneRequest? AskCloneDetails(string cloneFolder, Func<bool, CancellationToken, Task<GitHubListResult>> loadGitHubRepos)
    {
        var dialog = new CloneDialog(cloneFolder, loadGitHubRepos) { Owner = owner };
        return dialog.ShowDialog() == true ? new CloneRequest(dialog.Url, dialog.FolderName) : null;
    }

    public IReadOnlyList<string>? FindRepositories(FindReposViewModel search)
    {
        var dialog = new FindReposDialog(search) { Owner = owner };
        return dialog.ShowDialog() == true ? search.SelectedPaths : null;
    }

    public bool ConfirmDelete(string repoName, string repoPath, IReadOnlyList<string> warnings)
    {
        var text = $"Move the local folder of {repoName} to the Recycle Bin?\n\n{repoPath}\n\n"
                 + "Only this folder on your PC is removed. Nothing on GitHub or any other remote is touched.";
        return MessageDialog.Confirm(owner, "Delete local folder", text, warnings, "Move to Recycle Bin", destructive: true);
    }

    public bool ConfirmPublishAgain(string repoName, string branch, string goneUpstream)
    {
        var text = $"The remote branch {goneUpstream} no longer exists. It may have been deleted after a merge.\n\n"
                 + $"Push would create it again from your local branch {branch} in {repoName}.";
        return MessageDialog.Confirm(owner, "Publish the branch again?", text, [], "Publish again", destructive: false);
    }

    public void ShowError(string message) => MessageDialog.Show(owner, "RepoDeck", message);

    public string? AskGroupName(string title, string current, IReadOnlyList<string> existingGroups, bool offerUngrouped)
    {
        var dialog = new GroupNameDialog(title, current, existingGroups, offerUngrouped) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.GroupName : null;
    }

    public string? PickFolder(string currentFolder, string title)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = Directory.Exists(currentFolder) ? currentFolder : string.Empty,
        };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }
}
