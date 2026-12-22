namespace RepoDeck.Core.Git;

/// <summary>
/// The handful of git operations RepoDeck offers. None of them force-push, reset,
/// rebase or discard changes: pull only fast-forwards, push is a normal push,
/// and switching branch is refused by git when it would overwrite local changes or ignored files.
/// </summary>
public sealed class GitService(IGitRunner git)
{
    /// <summary>
    /// For the steps that write files in the working folder. Stopping git halfway leaves a half-updated
    /// folder and a lock file, so these steps can't be cancelled and get far longer than the usual limit
    /// (Git LFS may download big files here).
    /// </summary>
    private static readonly TimeSpan WorkingFolderLimit = TimeSpan.FromHours(1);

    public async Task<RepoStatus> GetStatusAsync(string repoPath, CancellationToken ct = default)
    {
        var result = await git.RunAsync(repoPath, ["status", "--porcelain=v2", "--branch", "--untracked-files=normal"], ct)
            .ConfigureAwait(false);
        if (!result.Success)
        {
            throw new GitException(result.Summary);
        }

        var status = StatusParser.Parse(result.StdOut);
        if (status.IsUnborn && status.Upstream is not null)
        {
            // A clone of an empty repository: no commits here yet, so git prints no ahead/behind line.
            // If the remote branch has commits by now, everything on it is "behind" and can be pulled.
            var count = await git.RunAsync(repoPath, ["rev-list", "--count", $"refs/remotes/{status.Upstream}", "--"], ct)
                .ConfigureAwait(false);
            if (count.Success && int.TryParse(count.StdOut.Trim(), out var behind))
            {
                status = status with { Ahead = 0, Behind = behind };
            }
        }
        else if (status is { Branch: { } branch, HasUpstream: false, IsUnborn: false }
            && await GetConfiguredUpstreamAsync(repoPath, branch, ct).ConfigureAwait(false) is { } configured)
        {
            // Git leaves the upstream out when this clone doesn't follow that branch, but it is published.
            status = status with
            {
                Upstream = $"{configured.Remote}/{configured.Ref["refs/heads/".Length..]}",
                UpstreamNotTracked = true,
            };
        }

        return status;
    }

    /// <summary>
    /// Lists what Commit would commit: one entry per path, read the same way as the Changed count
    /// (an untracked folder is one entry, shown with a trailing "/"). Throws <see cref="GitException"/> when git fails.
    /// </summary>
    public async Task<IReadOnlyList<ChangedFile>> ListChangesAsync(string repoPath, CancellationToken ct = default)
    {
        var result = await git.RunAsync(repoPath, ["status", "--porcelain=v1", "-z", "--untracked-files=normal"], ct)
            .ConfigureAwait(false);
        if (!result.Success)
        {
            throw new GitException(result.Summary);
        }

        return ChangeListParser.Parse(result.StdOut);
    }

    public async Task<IReadOnlyList<string>> GetRemotesAsync(string repoPath, CancellationToken ct = default)
    {
        var result = await git.RunAsync(repoPath, ["remote"], ct).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new GitException(result.Summary);
        }

        return SplitLines(result.StdOut);
    }

    public async Task<IReadOnlyList<BranchOption>> GetBranchesAsync(string repoPath, CancellationToken ct = default)
    {
        var refs = await git.RunAsync(repoPath, ["for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes"], ct)
            .ConfigureAwait(false);
        if (!refs.Success)
        {
            throw new GitException(refs.Summary);
        }

        var remotes = await GetRemotesAsync(repoPath, ct).ConfigureAwait(false);
        return BranchParser.Parse(SplitLines(refs.StdOut), remotes);
    }

    /// <summary>
    /// Finds the top folder of the repository that holds <paramref name="folder"/>.
    /// Returns no path when the folder isn't inside a repository; Error explains anything unexpected.
    /// </summary>
    public async Task<(string? TopLevel, string? Error)> GetTopLevelAsync(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder))
        {
            return (null, $"{folder} doesn't exist.");
        }

        var result = await git.RunAsync(folder, ["rev-parse", "--show-toplevel"], ct).ConfigureAwait(false);
        var top = result.StdOut.Trim();
        if (result.Success && top.Length > 0)
        {
            return (Scanning.RepoPaths.Normalize(top), null);
        }

        var text = result.StdErr;
        return text.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
            || text.Contains("must be run in a work tree", StringComparison.OrdinalIgnoreCase)
            || (result.Success && top.Length == 0)
            ? (null, null)
            : (null, result.Summary);
    }

    /// <summary>
    /// Downloads new commits from every remote. Changes no local branch and no file. It also forgets
    /// remote branches that were deleted on the remote (--prune), so a branch deleted after a merge
    /// shows as gone and Push asks before publishing it again. When only another remote can't be reached,
    /// the fetch still counts, with a note: the numbers of the current branch are right.
    /// </summary>
    public async Task<GitResult> FetchAsync(string repoPath, CancellationToken ct = default)
    {
        var all = await git.RunAsync(repoPath, ["fetch", "--all", "--prune"], ct).ConfigureAwait(false);
        if (all.Success || all.ExitCode < 0)
        {
            return all; // below zero: git didn't start or was stopped, so trying again makes no sense
        }

        var remotes = await git.RunAsync(repoPath, ["remote"], ct).ConfigureAwait(false);
        if (!remotes.Success || SplitLines(remotes.StdOut).Count < 2)
        {
            return all;
        }

        // Without a name git fetches the remote of the current branch, or origin.
        var own = await git.RunAsync(repoPath, ["fetch", "--prune"], ct).ConfigureAwait(false);
        return own.Success ? own with { Note = $"Fetched, but not from every remote: {all.Summary}" } : all;
    }

    /// <summary>
    /// Fast-forward only: never creates a merge commit and never rebases. Runs the two halves of
    /// "git pull" itself, because only "git merge" can be told to leave ignored files alone: a plain
    /// pull silently replaces your ignored .env when the remote starts tracking a file with that name.
    /// Only the download can be cancelled.
    /// </summary>
    public async Task<GitResult> PullAsync(string repoPath, CancellationToken ct = default)
    {
        var status = await GetStatusAsync(repoPath, ct).ConfigureAwait(false);
        if (status.IsDetached)
        {
            return GitResult.Fail("Not on a branch (detached HEAD), so there is nothing to pull into.");
        }

        if (!status.HasUpstream)
        {
            return GitResult.Fail($"Branch '{status.Branch}' isn't published yet, so there is nothing to pull. Push it first.");
        }

        if (status.UpstreamGone)
        {
            return GitResult.Fail($"The remote branch {status.Upstream} no longer exists.");
        }

        var fetch = await git.RunAsync(repoPath, ["fetch", "--prune"], ct).ConfigureAwait(false);
        if (!fetch.Success)
        {
            return fetch;
        }

        // A branch this clone doesn't follow has no remote-tracking branch; the fetch left it in FETCH_HEAD.
        var target = status.UpstreamNotTracked ? "FETCH_HEAD" : "@{upstream}";
        var upstream = await git.RunAsync(repoPath, ["rev-parse", "--verify", "--quiet", target + "^{commit}"], ct).ConfigureAwait(false);
        if (!upstream.Success)
        {
            return status.IsUnborn
                ? new GitResult(0, string.Empty, string.Empty) { Note = "Nothing to pull: the remote has no commits yet" }
                : GitResult.Fail($"The remote branch {status.Upstream} no longer exists.");
        }

        if (status.IsUnborn && await FindFileInTheWayAsync(repoPath, ct).ConfigureAwait(false) is { } inTheWay)
        {
            return GitResult.Fail(OverwriteMessage([inTheWay], "remote", "pull"));
        }

        ct.ThrowIfCancellationRequested();
        var submodules = await GetSubmodulesInStepAsync(repoPath).ConfigureAwait(false);
        var result = await git.RunAsync(repoPath, ["merge", "--ff-only", "--no-overwrite-ignore", target],
            CancellationToken.None, WorkingFolderLimit).ConfigureAwait(false);
        if (result.Success)
        {
            return await UpdateSubmodulesAsync(repoPath, submodules).ConfigureAwait(false) is { } problem
                ? result with { Note = $"Pulled, but {problem}" }
                : result;
        }

        if (result.Summary.Contains("Not possible to fast-forward", StringComparison.OrdinalIgnoreCase))
        {
            return result with
            {
                StdErr = "Your branch and the remote both have new commits, so it can't be fast-forwarded. "
                       + "Merge or rebase it in your usual Git tool. Nothing was changed.",
            };
        }

        return ExplainOverwrite(result, "remote", "pull");
    }

    /// <summary>
    /// The first file of the remote branch that already exists here. Only for a branch with no commits
    /// yet, where git replaces ignored files whatever it is told. Null when nothing is in the way.
    /// </summary>
    private async Task<string?> FindFileInTheWayAsync(string repoPath, CancellationToken ct)
    {
        var tree = await git.RunAsync(repoPath, ["ls-tree", "-r", "--name-only", "-z", "--full-tree", "@{upstream}"], ct).ConfigureAwait(false);
        return tree.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(f => File.Exists(System.IO.Path.Combine(repoPath, f)));
    }

    /// <summary>Git names the files in the way on lines the short summary leaves out, so say it in one line.</summary>
    private static GitResult ExplainOverwrite(GitResult result, string other, string action)
    {
        const string heading = "untracked working tree files would be overwritten";
        if (result.Success || !result.StdErr.Contains(heading, StringComparison.Ordinal))
        {
            return result;
        }

        var files = result.StdErr[result.StdErr.IndexOf(heading, StringComparison.Ordinal)..]
            .Split('\n').Skip(1)
            .TakeWhile(l => l.StartsWith('\t'))
            .Select(l => l.Trim())
            .ToList();
        return files.Count == 0 ? result : result with { StdErr = OverwriteMessage(files, other, action) };
    }

    private static string OverwriteMessage(IReadOnlyList<string> files, string other, string action)
    {
        var names = string.Join(", ", files.Take(3)) + (files.Count > 3 ? $" and {files.Count - 3} more" : string.Empty);
        return files.Count == 1
            ? $"The {other} has its own {names}, which would replace yours. Yours isn't in Git, so it couldn't be brought back. "
              + $"Move or rename it, then {action} again. Nothing was changed."
            : $"The {other} has its own versions of {names}, which would replace yours. Yours aren't in Git, so they couldn't be brought back. "
              + $"Move or rename them, then {action} again. Nothing was changed.";
    }

    /// <summary>
    /// The submodules that are checked out at exactly the commit this repository asks for. Only these
    /// follow along after a pull or a switch; one where you moved to another commit is yours and stays put.
    /// </summary>
    private async Task<HashSet<string>> GetSubmodulesInStepAsync(string repoPath)
    {
        var inStep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, commit) in await ListSubmodulesAsync(repoPath).ConfigureAwait(false))
        {
            if (await GetSubmoduleHeadAsync(repoPath, path).ConfigureAwait(false) == commit)
            {
                inStep.Add(path);
            }
        }

        return inStep;
    }

    /// <summary>
    /// Moves the given submodules to the commit this repository now asks for, as "git submodule update"
    /// does, but without replacing ignored files in them. Without this a submodule that moved on the
    /// remote looks like a change of yours. Returns what went wrong, or null.
    /// </summary>
    private async Task<string?> UpdateSubmodulesAsync(string repoPath, HashSet<string> inStepBefore)
    {
        if (inStepBefore.Count == 0)
        {
            return null;
        }

        var problems = new List<string>();
        foreach (var (path, commit) in await ListSubmodulesAsync(repoPath).ConfigureAwait(false))
        {
            if (!inStepBefore.Contains(path)
                || await GetSubmoduleHeadAsync(repoPath, path).ConfigureAwait(false) is not { } head
                || head == commit)
            {
                continue;
            }

            var folder = System.IO.Path.Combine(repoPath, path);
            var nested = await GetSubmodulesInStepAsync(folder).ConfigureAwait(false);
            if (!await HasCommitAsync(folder, commit).ConfigureAwait(false))
            {
                await git.RunAsync(folder, ["fetch"]).ConfigureAwait(false);
                if (!await HasCommitAsync(folder, commit).ConfigureAwait(false))
                {
                    // The commit may be on no branch any more; many servers still hand it out by name.
                    await git.RunAsync(folder, ["fetch", "origin", commit]).ConfigureAwait(false);
                }
            }

            var moved = await git.RunAsync(folder, ["switch", "--detach", "--no-overwrite-ignore", commit],
                CancellationToken.None, WorkingFolderLimit).ConfigureAwait(false);
            var problem = moved.Success
                ? await UpdateSubmodulesAsync(folder, nested).ConfigureAwait(false)
                : $"the submodule {path} couldn't be updated: {ExplainOverwrite(moved, "new version", "update").Summary}";
            if (problem is not null)
            {
                problems.Add(problem);
            }
        }

        return problems.Count == 0 ? null : string.Join(" ", problems);
    }

    private async Task<bool> HasCommitAsync(string repoPath, string commit) =>
        (await git.RunAsync(repoPath, ["cat-file", "-e", commit + "^{commit}"]).ConfigureAwait(false)).Success;

    /// <summary>The path of every submodule, and the commit this repository asks for.</summary>
    private async Task<List<(string Path, string Commit)>> ListSubmodulesAsync(string repoPath)
    {
        if (!File.Exists(System.IO.Path.Combine(repoPath, ".gitmodules")))
        {
            return [];
        }

        // "submodule.<name>.path\n<path>\0" for each one
        var config = await git.RunAsync(repoPath, ["config", "-z", "--file", ".gitmodules", "--get-regexp", @"^submodule\..*\.path$"]).ConfigureAwait(false);
        var paths = config.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e[(e.IndexOf('\n') + 1)..])
            .Where(p => p.Length > 0)
            .ToList();
        if (!config.Success || paths.Count == 0)
        {
            return [];
        }

        // "160000 <commit> 0\t<path>\0" for each one
        var index = await git.RunAsync(repoPath, ["--literal-pathspecs", "ls-files", "--stage", "-z", "--", .. paths]).ConfigureAwait(false);
        return index.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(e => e.StartsWith("160000 ", StringComparison.Ordinal))
            .Select(e => e.Split('\t', 2))
            .Where(p => p.Length == 2)
            .Select(p => (p[1], p[0].Split(' ')[1]))
            .ToList();
    }

    /// <summary>The commit a submodule is at, or null when it isn't checked out.</summary>
    private async Task<string?> GetSubmoduleHeadAsync(string repoPath, string path)
    {
        var folder = System.IO.Path.Combine(repoPath, path);
        var dotGit = System.IO.Path.Combine(folder, ".git");
        if (!File.Exists(dotGit) && !Directory.Exists(dotGit))
        {
            // Without its own .git, git would answer for the repository around it.
            return null;
        }

        var head = await git.RunAsync(folder, ["rev-parse", "--verify", "--quiet", "HEAD"]).ConfigureAwait(false);
        return head.Success ? head.StdOut.Trim() : null;
    }

    /// <summary>
    /// Pushes the current branch. When the branch has no upstream yet it is published to
    /// "origin" (or the only remote) and the upstream is set. A deleted upstream is recreated where it
    /// was: on the same remote, under the same name. Never uses --force.
    /// </summary>
    /// <param name="recreateGoneUpstream">
    /// When the branch's remote branch was deleted (often after a merge), pushing would create it
    /// again. That only happens when this is true; otherwise nothing is pushed.
    /// </param>
    public async Task<GitResult> PushAsync(string repoPath, bool recreateGoneUpstream = false, CancellationToken ct = default)
    {
        var status = await GetStatusAsync(repoPath, ct).ConfigureAwait(false);
        if (status.IsDetached)
        {
            return GitResult.Fail("Not on a branch (detached HEAD), so there is nothing to push.");
        }

        if (status.UpstreamGone && !recreateGoneUpstream)
        {
            return GitResult.Fail($"The remote branch {status.Upstream} no longer exists (it may have been deleted after a merge). "
                                + "Nothing was pushed. Press Push again if you want to publish it again.");
        }

        if (status.UpstreamNotTracked && !recreateGoneUpstream
            && await GetConfiguredUpstreamAsync(repoPath, status.Branch!, ct).ConfigureAwait(false) is { } published
            && (await git.RunAsync(repoPath, ["ls-remote", "--exit-code", published.Remote, published.Ref], ct).ConfigureAwait(false)).ExitCode == 2)
        {
            // Exit code 2 means the remote answered and has no such branch.
            return GitResult.Fail($"The remote branch {status.Upstream} no longer exists (it may have been deleted after a merge). "
                                + "Nothing was pushed. Publish it again in your usual Git tool if you still want it.");
        }

        if (status.HasUpstream && !status.UpstreamGone)
        {
            var pushed = await git.RunAsync(repoPath, ["push"], ct).ConfigureAwait(false);
            return pushed.Success && pushed.StdErr.Contains("Everything up-to-date", StringComparison.OrdinalIgnoreCase)
                ? pushed with { Note = "Nothing to push" }
                : ExplainRejectedPush(pushed);
        }

        if (status.UpstreamGone
            && await GetConfiguredUpstreamAsync(repoPath, status.Branch!, ct).ConfigureAwait(false) is { Remote: not "." } gone)
        {
            return ExplainRejectedPush(await git.RunAsync(repoPath,
                ["push", "--set-upstream", gone.Remote, $"refs/heads/{status.Branch}:{gone.Ref}"], ct).ConfigureAwait(false));
        }

        var remotes = await GetRemotesAsync(repoPath, ct).ConfigureAwait(false);
        string remote;
        if (remotes.Contains("origin"))
        {
            remote = "origin";
        }
        else if (remotes.Count == 1)
        {
            remote = remotes[0];
        }
        else if (remotes.Count == 0)
        {
            return GitResult.Fail("This repository has no remote to push to.");
        }
        else
        {
            return GitResult.Fail("This branch has no upstream and there are several remotes. Set the upstream once in your usual Git tool.");
        }

        return ExplainRejectedPush(await git.RunAsync(repoPath, ["push", "--set-upstream", remote, status.Branch!], ct)
            .ConfigureAwait(false));
    }

    /// <summary>The remote and the branch on it ("refs/heads/feature") that a local branch is set up to follow, or null.</summary>
    private async Task<(string Remote, string Ref)?> GetConfiguredUpstreamAsync(string repoPath, string branch, CancellationToken ct)
    {
        var merge = await git.RunAsync(repoPath, ["config", "--get", $"branch.{branch}.merge"], ct).ConfigureAwait(false);
        var name = merge.StdOut.Trim();
        if (!merge.Success || !name.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            return null;
        }

        var remote = await git.RunAsync(repoPath, ["config", "--get", $"branch.{branch}.remote"], ct).ConfigureAwait(false);
        return remote.Success && remote.StdOut.Trim() is { Length: > 0 } r ? (r, name) : null;
    }

    /// <summary>Git's rejection text is long and its hints are dropped, so say in one line what to do.</summary>
    private static GitResult ExplainRejectedPush(GitResult result) =>
        !result.Success && result.StdErr.Contains("[rejected]", StringComparison.Ordinal)
        && (result.StdErr.Contains("fetch first", StringComparison.Ordinal) || result.StdErr.Contains("non-fast-forward", StringComparison.Ordinal))
            ? result with { StdErr = "The remote has new commits that you don't have yet. Pull first, then push. Nothing was pushed." }
            : result;

    /// <summary>Stages every change in the repository (new, changed and deleted files) and commits it.</summary>
    public async Task<GitResult> CommitAllAsync(string repoPath, string message, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return GitResult.Fail("A commit message is needed.");
        }

        // "git add --all" would mark conflicted files as resolved and commit their conflict markers.
        var status = await GetStatusAsync(repoPath, ct).ConfigureAwait(false);
        if (status.Conflicts > 0)
        {
            return GitResult.Fail(ConflictMessage(status.Conflicts));
        }

        var nested = await FindNestedRepositoriesAsync(repoPath, ct).ConfigureAwait(false);
        if (nested.Count > 0)
        {
            return GitResult.Fail(NestedRepositoryMessage(nested));
        }

        var add = await git.RunAsync(repoPath, ["add", "--all"], ct).ConfigureAwait(false);
        if (!add.Success)
        {
            return add;
        }

        return await git.RunAsync(repoPath, ["commit", "-m", message.Trim()], ct).ConfigureAwait(false);
    }

    /// <summary>
    /// New folders that are Git repositories of their own (each path ends in "/"). "git add" would store
    /// only a link to them, without their files and without saying where they come from.
    /// </summary>
    public async Task<IReadOnlyList<string>> FindNestedRepositoriesAsync(string repoPath, CancellationToken ct = default)
    {
        // Git lists new files one by one here; only a repository inside this one stays a single "folder/" entry.
        var result = await git.RunAsync(repoPath, ["ls-files", "--others", "--exclude-standard", "-z"], ct).ConfigureAwait(false);
        return result.Success
            ? result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(p => p.EndsWith('/')).ToList()
            : [];
    }

    /// <summary>Why Commit is refused while a new folder is a repository of its own.</summary>
    public static string NestedRepositoryMessage(IReadOnlyList<string> nested) =>
        $"{string.Join(", ", nested.Take(3))}{(nested.Count > 3 ? $" and {nested.Count - 3} more" : string.Empty)} "
        + $"{(nested.Count == 1 ? "is a Git repository of its own" : "are Git repositories of their own")}, so this repository can't store the files in it. "
        + "Add the folder to .gitignore, or add it as a submodule in your usual Git tool, then commit. Nothing was committed.";

    /// <summary>
    /// Switches to a local branch, or creates a local tracking branch for a remote one.
    /// Git refuses (and changes nothing) when uncommitted changes or ignored files would be overwritten.
    /// </summary>
    public async Task<GitResult> SwitchBranchAsync(string repoPath, BranchOption branch, CancellationToken ct = default)
    {
        if (branch.Kind is not (BranchKind.Local or BranchKind.Remote))
        {
            return GitResult.Fail("Pick a branch to switch to.");
        }

        ct.ThrowIfCancellationRequested();
        var submodules = await GetSubmodulesInStepAsync(repoPath).ConfigureAwait(false);
        var result = await git.RunAsync(repoPath, branch.Kind == BranchKind.Local
                ? ["switch", "--no-overwrite-ignore", branch.LocalName]
                : ["switch", "--no-overwrite-ignore", "--track", branch.DisplayName],
            CancellationToken.None, WorkingFolderLimit).ConfigureAwait(false);
        if (!result.Success)
        {
            return ExplainOverwrite(result, "other branch", "switch");
        }

        return await UpdateSubmodulesAsync(repoPath, submodules).ConfigureAwait(false) is { } problem
            ? result with { Note = $"Switched to {branch.LocalName}, but {problem}" }
            : result;
    }

    /// <summary>
    /// Clones <paramref name="url"/> into a new folder <paramref name="folderName"/> under
    /// <paramref name="parentFolder"/>. Refuses when that folder already exists, so nothing is overwritten.
    /// Returns the result and the full path of the new repository.
    /// </summary>
    public async Task<(GitResult Result, string Path)> CloneAsync(string url, string parentFolder, string folderName, CancellationToken ct = default)
    {
        url = url?.Trim() ?? string.Empty;
        folderName = folderName?.Trim() ?? string.Empty;
        if (url.Length == 0)
        {
            return (GitResult.Fail("Paste the address of the repository to clone."), string.Empty);
        }

        if (!CloneTarget.IsValidFolderName(folderName))
        {
            return (GitResult.Fail($"'{folderName}' can't be used as a folder name."), string.Empty);
        }

        var target = System.IO.Path.Combine(parentFolder, folderName);
        if (Directory.Exists(target) || File.Exists(target))
        {
            return (GitResult.Fail($"{target} already exists. Pick another folder name."), target);
        }

        try
        {
            Directory.CreateDirectory(parentFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (GitResult.Fail($"Couldn't use the folder {parentFolder}: {ex.Message}"), target);
        }

        // "--" stops git from reading an address that starts with "-" as an option.
        GitResult result;
        try
        {
            result = await git.RunAsync(parentFolder, ["clone", "--", url, folderName], ct, TimeSpan.FromHours(1))
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The folder did not exist before this call, so whatever is there now is a half-made clone.
            var leftover = await RemoveFailedCloneFolderAsync(parentFolder, folderName).ConfigureAwait(false);
            return (GitResult.Fail(leftover is null
                ? "Clone cancelled. Nothing was left behind."
                : $"Clone cancelled, but the partly cloned folder {target} couldn't be removed: {leftover}"), target);
        }

        if (!result.Success)
        {
            var leftover = await RemoveFailedCloneFolderAsync(parentFolder, folderName).ConfigureAwait(false);
            if (leftover is not null)
            {
                result = GitResult.Fail($"{result.Summary} The partly cloned folder {target} couldn't be removed: {leftover}");
            }
        }

        return (result, target);
    }

    /// <summary>
    /// Deletes the folder a failed clone created, and nothing else. Only called when the folder did not
    /// exist before the clone started. Never follows links or junctions. Returns null when nothing is
    /// left, otherwise the reason it couldn't be removed.
    /// </summary>
    private static async Task<string?> RemoveFailedCloneFolderAsync(string parentFolder, string folderName)
    {
        // Git that was just stopped can hold its files for a moment, so try a few times.
        string? problem = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(200).ConfigureAwait(false);
            }

            problem = RemoveFailedCloneFolder(parentFolder, folderName, out var retry);
            if (problem is null || !retry)
            {
                break;
            }
        }

        return problem;
    }

    private static string? RemoveFailedCloneFolder(string parentFolder, string folderName, out bool retry)
    {
        retry = false;
        try
        {
            var parent = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(parentFolder));
            var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(parentFolder, folderName));
            var directParent = System.IO.Path.GetDirectoryName(target);
            if (directParent is null
                || !string.Equals(System.IO.Path.TrimEndingDirectorySeparator(directParent), parent, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(System.IO.Path.GetFileName(target), folderName, StringComparison.OrdinalIgnoreCase))
            {
                return "it is not directly inside the clone folder";
            }

            var info = new DirectoryInfo(target);
            if (!info.Exists)
            {
                return null;
            }

            // A clone makes its .git folder first. A folder with files but no .git was not made by
            // this clone (something else created it in the meantime), so it is left alone.
            if (!Directory.Exists(System.IO.Path.Combine(target, ".git")) && info.EnumerateFileSystemInfos().Any())
            {
                return "it doesn't look like a clone, so it was left alone";
            }

            retry = true;
            DeleteTreeWithoutFollowingLinks(info);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return ex.Message;
        }
    }

    private static void DeleteTreeWithoutFollowingLinks(DirectoryInfo directory)
    {
        if (!RepoDeck.Core.Tools.FileLinks.IsLink(directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos().ToList())
            {
                if (entry is DirectoryInfo sub)
                {
                    DeleteTreeWithoutFollowingLinks(sub);
                }
                else
                {
                    DeleteClearingReadOnly(entry);
                }
            }
        }

        // For a link this removes the link itself, not what it points to.
        DeleteClearingReadOnly(directory);
    }

    private static void DeleteClearingReadOnly(FileSystemInfo entry)
    {
        // Git marks its object files read-only.
        if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
        {
            entry.Attributes &= ~FileAttributes.ReadOnly;
        }

        entry.Delete();
    }

    /// <summary>
    /// What would be lost if this repository folder were deleted: uncommitted files, commits on
    /// local branches that no remote has, stashes, and whether there's a remote at all.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetDeleteWarningsAsync(string repoPath, CancellationToken ct = default)
    {
        var warnings = new List<string>();
        try
        {
            var status = await GetStatusAsync(repoPath, ct).ConfigureAwait(false);
            if (status.ChangedFiles > 0)
            {
                // A new folder counts as one change, however many files are in it.
                warnings.Add($"{status.ChangedFiles} uncommitted {Plural(status.ChangedFiles, "change")} will be lost.");
            }

            var worktrees = await GetWorktreeFoldersAsync(repoPath, ct).ConfigureAwait(false);
            var mainFolder = worktrees is { Count: > 0 } && await IsLinkedWorktreeAsync(repoPath, ct).ConfigureAwait(false)
                ? worktrees[0]
                : null;

            if (mainFolder is not null)
            {
                // A linked worktree: branches, commits, stashes and the remote setup all live in the
                // main repository, which stays on disk. Only this folder's own files are lost.
                warnings.Add($"This folder is a linked Git worktree. Its branches and commits live in the main repository at {mainFolder}, "
                    + "which is not deleted. Git will keep a stale worktree entry there until you run \"git worktree prune\".");
            }
            else
            {
                var remotes = await GetRemotesAsync(repoPath, ct).ConfigureAwait(false);
                if (remotes.Count == 0)
                {
                    warnings.Add("This repository has no remote, so this folder may be the only copy.");
                }
                else
                {
                    // HEAD is counted too: commits made on a detached HEAD are on no branch at all.
                    // A repository with no commits has no HEAD to count, so that case counts branches only.
                    var unpushed = await git.RunAsync(repoPath, status.IsUnborn
                            ? ["rev-list", "--count", "--branches", "--not", "--remotes"]
                            : ["rev-list", "--count", "HEAD", "--branches", "--not", "--remotes"], ct)
                        .ConfigureAwait(false);
                    if (unpushed.Success && int.TryParse(unpushed.StdOut.Trim(), out var count) && count > 0)
                    {
                        var where = status.IsDetached ? "local branches or the detached HEAD" : "local branches";
                        warnings.Add($"{count} {Plural(count, "commit")} on {where} {(count == 1 ? "isn't" : "aren't")} on any remote and will be lost.");
                    }
                }

                // A tag may well be on a remote too, but git can't tell without asking the remote.
                var tagged = remotes.Count == 0 ? null : await git.RunAsync(repoPath, status.IsUnborn
                        ? ["rev-list", "--count", "--tags", "--not", "--branches", "--remotes"]
                        : ["rev-list", "--count", "--tags", "--not", "HEAD", "--branches", "--remotes"], ct)
                    .ConfigureAwait(false);
                if (tagged is { Success: true } && int.TryParse(tagged.StdOut.Trim(), out var onTags) && onTags > 0)
                {
                    warnings.Add($"{onTags} {Plural(onTags, "commit")} {(onTags == 1 ? "is" : "are")} only on a tag, not on any branch, "
                        + "and will be lost unless that tag is on a remote.");
                }

                var stashes = await git.RunAsync(repoPath, ["stash", "list"], ct).ConfigureAwait(false);
                var stashCount = stashes.Success ? SplitLines(stashes.StdOut).Count : 0;
                if (stashCount > 0)
                {
                    warnings.Add($"{stashCount} {Plural(stashCount, "stash", "stashes")} will be lost.");
                }

                if (worktrees is { Count: > 1 })
                {
                    var linked = worktrees.Skip(1).ToList();
                    warnings.Add($"{linked.Count} linked {Plural(linked.Count, "worktree")} ({string.Join(", ", linked)}) "
                        + $"{(linked.Count == 1 ? "belongs" : "belong")} to this repository and will stop working.");
                }
            }

            var ignored = await GetIgnoredEntriesAsync(repoPath, ct).ConfigureAwait(false);
            if (ignored.Count > 0)
            {
                var examples = string.Join(", ", ignored.Take(3));
                warnings.Add(ignored.Count == 1
                    ? $"1 ignored file or folder (such as {examples}) is not in Git and will be lost."
                    : $"{ignored.Count} ignored files or folders (such as {examples}) are not in Git and will be lost.");
            }
        }
        catch (GitException ex)
        {
            warnings.Add($"Couldn't read this repository ({ex.Message}), so RepoDeck can't tell what would be lost.");
        }

        return warnings;
    }

    /// <summary>
    /// Top-level entries Git ignores (".env", "bin/"). Git collapses an ignored folder such as
    /// node_modules into one entry, so this stays fast and short.
    /// </summary>
    private async Task<List<string>> GetIgnoredEntriesAsync(string repoPath, CancellationToken ct)
    {
        var result = await git.RunAsync(repoPath, ["status", "--porcelain", "--ignored", "--untracked-files=normal"], ct).ConfigureAwait(false);
        if (!result.Success)
        {
            return [];
        }

        return result.StdOut.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("!! ", StringComparison.Ordinal))
            .Select(l => l[3..].Trim('"'))
            .ToList();
    }

    /// <summary>
    /// Folders of all worktrees of this repository; the first is the main one. Null when it can't be read.
    /// Worktrees whose folder is already gone (prunable) are left out.
    /// </summary>
    private async Task<List<string>?> GetWorktreeFoldersAsync(string repoPath, CancellationToken ct)
    {
        var result = await git.RunAsync(repoPath, ["worktree", "list", "--porcelain"], ct).ConfigureAwait(false);
        if (!result.Success)
        {
            return null;
        }

        var folders = new List<string>();
        var prunable = false;
        string? current = null;
        foreach (var line in result.StdOut.Split('\n').Select(l => l.TrimEnd('\r')).Append(string.Empty))
        {
            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                current = line["worktree ".Length..];
                prunable = false;
            }
            else if (line.StartsWith("prunable", StringComparison.Ordinal))
            {
                prunable = true;
            }
            else if (line.Length == 0 && current is not null)
            {
                if (folders.Count == 0 || !prunable)
                {
                    folders.Add(current);
                }

                current = null;
            }
        }

        return folders;
    }

    /// <summary>
    /// A linked worktree has its own Git folder inside the main repository's shared one, so the two
    /// differ; in a main working tree they are the same folder. When in doubt this says "not linked",
    /// which keeps every warning.
    /// </summary>
    private async Task<bool> IsLinkedWorktreeAsync(string repoPath, CancellationToken ct)
    {
        var result = await git.RunAsync(repoPath, ["rev-parse", "--git-dir", "--git-common-dir"], ct).ConfigureAwait(false);
        var lines = SplitLines(result.StdOut);
        if (!result.Success || lines.Count != 2)
        {
            return false;
        }

        try
        {
            var root = System.IO.Path.GetFullPath(repoPath);
            var own = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(lines[0], root));
            var shared = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(lines[1], root));
            return !string.Equals(own, shared, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    /// <summary>Why Commit is refused while a merge has unresolved conflicts.</summary>
    public static string ConflictMessage(int conflicts) =>
        $"{conflicts} {(conflicts == 1 ? "file still has a merge conflict" : "files still have merge conflicts")}. "
        + "Resolve them in your usual Git tool, then commit. Nothing was committed.";

    private static string Plural(int n, string one, string? many = null) => n == 1 ? one : many ?? one + "s";

    private static List<string> SplitLines(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r').Trim()).Where(l => l.Length > 0).ToList();
}
