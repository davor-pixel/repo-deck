using System.ComponentModel;
using RepoDeck.Core.Deleting;
using RepoDeck.Core.Git;

namespace RepoDeck.Core.ViewModels;

/// <summary>One row on the screen: one repository.</summary>
public sealed class RepoRowViewModel : ObservableObject
{
    private string _name;
    private readonly GitService _git;
    private readonly IUserPrompts _prompts;
    private readonly RepoRemover? _remover;
    private IReadOnlyList<BranchOption> _branches = [];
    private BranchOption? _selectedBranch;
    private bool _suppressSwitch;
    private bool _isBusy;
    private readonly object _busyGate = new();
    private int _busyCount;
    private Task _tail = Task.CompletedTask;
    private IReadOnlyList<BranchOption>? _allBranches;
    private int _branchesVersion;
    private bool _branchesStale = true;
    private RepoStatus? _status;
    private string _message = string.Empty;
    private bool _isError;
    private MessageSource _messageSource;
    private bool _fetchFailed;

    // The result line that was there before a background fetch problem was added to it.
    private (string Text, bool IsError)? _beforeFetchProblem;
    private bool _isVisible = true;

    public RepoRowViewModel(string path, string name, GitService git, IUserPrompts prompts,
        FeatureToggles? features = null, RepoRemover? remover = null)
    {
        Path = path;
        _name = name;
        _git = git;
        _prompts = prompts;
        _remover = remover;
        Features = features ?? new FeatureToggles(new Settings.AppSettings());
        PullCommand = new AsyncCommand(PullAsync, () => !IsBusy);
        PushCommand = new AsyncCommand(PushAsync, () => !IsBusy && Features.ShowPush);
        CommitCommand = new AsyncCommand(CommitAsync, () => !IsBusy && Features.ShowCommit && ChangedFiles > 0);
        DeleteCommand = new AsyncCommand(DeleteAsync, () => !IsBusy && Features.ShowDelete && _remover is not null);
        RemoveFromListCommand = new AsyncCommand(() =>
        {
            RemoveFromListRequested?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }, () => !IsBusy);
        MoveToGroupCommand = new AsyncCommand(() =>
        {
            MoveToGroupRequested?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        });
        Features.PropertyChanged += OnFeaturesChanged;
    }

    /// <summary>Raised when the user asks to put this repository in another group.</summary>
    public event EventHandler? MoveToGroupRequested;

    /// <summary>Puts the repository in another group. Only changes RepoDeck's list.</summary>
    public AsyncCommand MoveToGroupCommand { get; }

    /// <summary>Raised when the user asks to stop showing this repository. The folder is left alone.</summary>
    public event EventHandler? RemoveFromListRequested;

    /// <summary>Stops tracking the repository in RepoDeck. Doesn't touch the folder.</summary>
    public AsyncCommand RemoveFromListCommand { get; }

    private const string MissingFolderText = "This folder no longer exists. Right-click and choose Remove from list.";

    /// <summary>Raised after the folder was moved to the Recycle Bin, so the list can drop the row.</summary>
    public event EventHandler? Removed;

    /// <summary>Which buttons are switched on in settings. Shared by all rows.</summary>
    public FeatureToggles Features { get; }

    public AsyncCommand DeleteCommand { get; }

    /// <summary>Stops listening to the settings when the row leaves the list.</summary>
    public void Detach() => Features.PropertyChanged -= OnFeaturesChanged;

    private void OnFeaturesChanged(object? sender, PropertyChangedEventArgs e)
    {
        PushCommand.RaiseCanExecuteChanged();
        CommitCommand.RaiseCanExecuteChanged();
        DeleteCommand.RaiseCanExecuteChanged();
    }

    public string Path { get; }
    /// <summary>Can change when the list does (a repository with the same name is added or removed).</summary>
    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    public AsyncCommand PullCommand { get; }
    public AsyncCommand PushCommand { get; }
    public AsyncCommand CommitCommand { get; }

    /// <summary>The last operation this row started; tests await it.</summary>
    internal Task CurrentOperation { get; private set; } = Task.CompletedTask;

    public IReadOnlyList<BranchOption> Branches
    {
        get => _branches;
        private set => SetField(ref _branches, value);
    }

    /// <summary>Bound to the branch dropdown. Picking another branch switches to it.</summary>
    public BranchOption? SelectedBranch
    {
        get => _selectedBranch;
        set
        {
            if (!SetField(ref _selectedBranch, value) || _suppressSwitch || value is null)
            {
                return;
            }

            if (value.Kind == BranchKind.Detached || (value.Kind == BranchKind.Local && value.LocalName == _status?.Branch))
            {
                return;
            }

            // A failed switch puts the old choice back (LoadAsync sets the selection to the real branch).
            // If the row is busy, the switch waits its turn.
            CurrentOperation = RunOperationAsync($"Switching to {value.DisplayName}…",
                () => _git.SwitchBranchAsync(Path, value), $"Switched to {value.LocalName}", invalidatesBranches: true);
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                PullCommand.RaiseCanExecuteChanged();
                PushCommand.RaiseCanExecuteChanged();
                CommitCommand.RaiseCanExecuteChanged();
                DeleteCommand.RaiseCanExecuteChanged();
                RemoveFromListCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public RepoStatus? Status
    {
        get => _status;
        private set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(BehindText));
                OnPropertyChanged(nameof(AheadText));
                OnPropertyChanged(nameof(ChangedFiles));
                OnPropertyChanged(nameof(ChangedText));
                OnPropertyChanged(nameof(IsBehind));
                OnPropertyChanged(nameof(IsAhead));
                OnPropertyChanged(nameof(HasChanges));
                OnPropertyChanged(nameof(UpstreamText));
                OnPropertyChanged(nameof(BranchName));
                OnPropertyChanged(nameof(NeedsAttention));
                OnPropertyChanged(nameof(UpstreamChipText));
                OnPropertyChanged(nameof(UpstreamChipTip));
                OnPropertyChanged(nameof(ShowUpstreamChip));
                OnPropertyChanged(nameof(ShowCounts));
                CommitCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int ChangedFiles => _status?.ChangedFiles ?? 0;
    public bool HasChanges => ChangedFiles > 0;
    public bool IsBehind => (_status?.Behind ?? 0) > 0;
    public bool IsAhead => (_status?.Ahead ?? 0) > 0;

    /// <summary>The current branch, or empty when HEAD is detached or the status isn't known.</summary>
    public string BranchName => _status?.Branch ?? string.Empty;

    /// <summary>
    /// Worth a look: behind, uncommitted changes, unpushed commits, or an error on the row.
    /// A branch that was never published has no ahead count, so it isn't counted here.
    /// </summary>
    public bool NeedsAttention => IsBehind || HasChanges || IsAhead || IsError;

    /// <summary>False while the filter hides this row. The row itself stays in its lists and keeps its state.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set => SetField(ref _isVisible, value);
    }

    /// <summary>True when every word is part of the name, the folder path or the current branch (any case).</summary>
    public bool MatchesWords(IReadOnlyList<string> words) =>
        words.All(w => Name.Contains(w, StringComparison.OrdinalIgnoreCase)
            || Path.Contains(w, StringComparison.OrdinalIgnoreCase)
            || BranchName.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>Short label shown instead of the behind and ahead pills when they mean nothing; empty otherwise.</summary>
    public string UpstreamChipText => _status switch
    {
        { IsDetached: true } => "Detached",
        { HasUpstream: false } => "Not published",
        { UpstreamNotTracked: true } => "Not followed",
        { UpstreamGone: true } => "Remote gone",
        _ => string.Empty,
    };

    /// <summary>One sentence on what the label means and what to do about it.</summary>
    public string UpstreamChipTip => _status switch
    {
        { IsDetached: true } => "HEAD isn't on a branch, so there is nothing to compare. Pick a branch to go back to one.",
        { HasUpstream: false } => "This branch isn't on the remote yet. Push publishes it.",
        { UpstreamNotTracked: true } => "This branch is on the remote, but this clone only follows some branches, so there are no counts. Pull and Push still work.",
        { UpstreamGone: true } => "The remote branch was deleted. Push publishes it again; switch to another branch if it was merged.",
        _ => string.Empty,
    };

    public bool ShowUpstreamChip => UpstreamChipText.Length > 0;

    /// <summary>The behind and ahead pills show unless the label replaces them (also while status is loading).</summary>
    public bool ShowCounts => !ShowUpstreamChip;

    // The window puts an arrow icon in front of these, so the text is the number alone.
    public string BehindText => _status?.Behind is int b ? b.ToString() : "–";
    public string AheadText => _status?.Ahead is int a ? a.ToString() : "–";
    public string ChangedText => _status is null ? "–" : _status.Conflicts > 0
        ? $"{_status.ChangedFiles} ({_status.Conflicts} conflict{(_status.Conflicts == 1 ? "" : "s")})"
        : _status.ChangedFiles.ToString();

    /// <summary>Upstream branch, or a note when there is none.</summary>
    public string UpstreamText => _status switch
    {
        null => string.Empty,
        { IsDetached: true } => "Detached HEAD",
        { HasUpstream: false } => "Not published",
        { UpstreamNotTracked: true } => $"{_status.Upstream} (not followed by this clone)",
        { UpstreamGone: true } => $"{_status.Upstream} is gone",
        _ => _status.Upstream!,
    };

    /// <summary>The row's last result or error.</summary>
    public string Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    public bool IsError
    {
        get => _isError;
        private set
        {
            if (SetField(ref _isError, value))
            {
                OnPropertyChanged(nameof(NeedsAttention));
            }
        }
    }

    /// <summary>True when the red line is about reaching the repository or its remote, not about a button you pressed.</summary>
    public bool CouldNotFetch => _fetchFailed || (IsError && _messageSource == MessageSource.Load);

    /// <summary>Where the line under the name came from, so a quiet refresh knows what it may clear.</summary>
    private enum MessageSource
    {
        None,
        /// <summary>Reading status failed, or the folder is gone.</summary>
        Load,
        /// <summary>A fetch.</summary>
        Fetch,
        /// <summary>Something you asked for on this row: pull, push, commit, switch, Pull all.</summary>
        Action,
    }

    private void SetMessage(string text, bool isError, MessageSource source)
    {
        Message = text;
        IsError = isError;
        _messageSource = text.Length == 0 ? MessageSource.None : source;
        _fetchFailed = isError && source == MessageSource.Fetch;
        _beforeFetchProblem = null;
    }

    /// <summary>
    /// Shows that a fetch failed. The result of something you asked for (a failed pull, a Pull all skip
    /// reason) stays in front of it, so a background fetch never hides it.
    /// </summary>
    private void ShowFetchProblem(string problem)
    {
        var kept = _beforeFetchProblem
            ?? (_messageSource == MessageSource.Action && Message.Length > 0 ? (Message, IsError) : null);
        if (kept is not { } before)
        {
            SetMessage(problem, true, MessageSource.Fetch);
            return;
        }

        SetMessage($"{before.Text.TrimEnd('.')}. The latest fetch failed too: {problem}", true, MessageSource.Action);
        _fetchFailed = true;
        _beforeFetchProblem = before;
    }

    /// <summary>Fetching works again: drops the fetch problem and puts back the line it was added to.</summary>
    private void ClearFetchProblem()
    {
        if (!_fetchFailed)
        {
            return;
        }

        if (_beforeFetchProblem is { } before)
        {
            SetMessage(before.Text, before.IsError, MessageSource.Action);
        }
        else
        {
            SetMessage(string.Empty, false, MessageSource.None);
        }
    }

    /// <summary>
    /// Used by Pull all: pulls only when it is clearly safe (behind, nothing uncommitted, no local
    /// commits of its own, on a branch with an upstream). Otherwise leaves the repository alone and
    /// says why on the row.
    /// </summary>
    public async Task<PullAllOutcome> PullIfSafeAsync()
    {
        if (IsBusy)
        {
            return PullAllOutcome.Busy;
        }

        if (CouldNotFetch)
        {
            // The behind count can't be trusted, and the row already says what went wrong.
            return PullAllOutcome.FetchFailed;
        }

        if (_status is not { } status)
        {
            return PullAllOutcome.NothingToDo;
        }

        var decision = PullSafety.Evaluate(status);
        if (decision.Kind == PullDecisionKind.NothingToPull)
        {
            return PullAllOutcome.NothingToDo;
        }

        if (decision.Kind == PullDecisionKind.Skip)
        {
            SetMessage($"Skipped by Pull all: {decision.Reason}", false, MessageSource.Action);
            return PullAllOutcome.Skipped;
        }

        await PullAsync();
        return IsError ? PullAllOutcome.Failed : PullAllOutcome.Pulled;
    }

    /// <summary>Shows that this repository was just cloned.</summary>
    public void MarkCloned()
    {
        SetMessage("Cloned", false, MessageSource.Action);
    }

    /// <summary>Reads status and branches again. Local only; no network.</summary>
    /// <param name="keepResult">
    /// Leave the last result or error on the row. Used when the window gets focus, so a failed pull
    /// or a Pull all skip reason stays readable until you do something else with the row.
    /// </param>
    public Task RefreshAsync(bool keepResult = false)
    {
        if (IsBusy)
        {
            return CurrentOperation;
        }

        CurrentOperation = RunAsync(async () =>
        {
            if (!keepResult)
            {
                SetMessage(string.Empty, false, MessageSource.None);

                // Pressing Refresh also picks up branches made outside RepoDeck the next time the dropdown opens.
                InvalidateBranches();
            }

            await LoadAsync();
        }, MessageSource.Load);
        return CurrentOperation;
    }

    /// <summary>Fetches from the remotes, then refreshes the row.</summary>
    /// <param name="keepResult">
    /// For the background fetch: leave the last result on the row. Only a fetch problem is shown,
    /// and an earlier fetch problem is cleared once fetching works again.
    /// </param>
    public Task FetchAsync(bool keepResult = false)
    {
        if (IsBusy)
        {
            return CurrentOperation;
        }

        CurrentOperation = keepResult
            ? RunAsync(async () =>
            {
                if (Directory.Exists(Path))
                {
                    var result = await _git.FetchAsync(Path);
                    InvalidateBranches();
                    if (!result.Success)
                    {
                        ShowFetchProblem(result.Summary);
                    }
                    else
                    {
                        ClearFetchProblem();
                    }
                }

                await LoadAsync();
            }, MessageSource.Fetch)
            : RunOperationAsync("Fetching…", () => _git.FetchAsync(Path), string.Empty, MessageSource.Fetch,
                invalidatesBranches: true);
        return CurrentOperation;
    }

    private Task PullAsync()
    {
        CurrentOperation = RunOperationAsync("Pulling…", () => _git.PullAsync(Path), "Pulled", invalidatesBranches: true);
        return CurrentOperation;
    }

    private Task PushAsync()
    {
        // The remote branch was deleted (often after a merge). Pushing would bring it back, so ask first.
        // The row counts as busy while the question is open, so a background refresh leaves it alone.
        BeginBusy();
        try
        {
            var recreate = false;
            if (_status is { UpstreamGone: true, Upstream: { } goneUpstream } status)
            {
                if (!_prompts.ConfirmPublishAgain(Name, status.Branch ?? string.Empty, goneUpstream))
                {
                    return Task.CompletedTask;
                }

                recreate = true;
            }

            // Starts its own busy count before this one ends, so IsBusy never dips in between.
            CurrentOperation = RunOperationAsync("Pushing…", () => _git.PushAsync(Path, recreate), "Pushed",
                invalidatesBranches: true);
            return CurrentOperation;
        }
        finally
        {
            EndBusy();
        }
    }

    private Task CommitAsync()
    {
        if (_status is { Conflicts: > 0 } conflicted)
        {
            // Committing now would commit the conflict markers. Say why instead of asking for a message.
            SetMessage(GitService.ConflictMessage(conflicted.Conflicts), true, MessageSource.Action);
            return Task.CompletedTask;
        }

        // One queued operation: the row counts as busy while the list loads and the dialog is open, so a
        // background refresh leaves it alone, and anything asked for meanwhile waits its turn.
        CurrentOperation = RunAsync(async () =>
        {
            if (!Directory.Exists(Path))
            {
                await LoadAsync();
                return;
            }

            IReadOnlyList<ChangedFile>? changes;
            try
            {
                changes = await _git.ListChangesAsync(Path);
            }
            catch (GitException)
            {
                changes = null; // the dialog still opens, with the count and a note
            }

            if (changes is not null)
            {
                var conflicts = changes.Count(c => c.Kind == ChangeKind.Conflict);
                if (conflicts > 0)
                {
                    SetMessage(GitService.ConflictMessage(conflicts), true, MessageSource.Action);
                    await LoadAsync();
                    return;
                }

                if (changes.Count == 0)
                {
                    SetMessage("Nothing to commit.", false, MessageSource.Action);
                    await LoadAsync();
                    return;
                }
            }

            var nested = await _git.FindNestedRepositoriesAsync(Path);
            if (nested.Count > 0)
            {
                // Say so before a message is typed that couldn't be used.
                SetMessage(GitService.NestedRepositoryMessage(nested), true, MessageSource.Action);
                return;
            }

            var message = _prompts.AskCommitMessage(Name, changes?.Count ?? ChangedFiles, changes);
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            await RunOperationBodyAsync("Committing…", () => _git.CommitAllAsync(Path, message), "Committed",
                MessageSource.Action, invalidatesBranches: false);
        });
        return CurrentOperation;
    }

    /// <summary>
    /// Deletes the local folder only (to the Recycle Bin), after showing what would be lost
    /// and getting a yes. Nothing on GitHub or any other remote is touched.
    /// </summary>
    private Task DeleteAsync()
    {
        if (_remover is null || !Features.ShowDelete)
        {
            return Task.CompletedTask;
        }

        CurrentOperation = RunAsync(async () =>
        {
            SetMessage("Checking what would be lost…", false, MessageSource.Action);
            var warnings = await _git.GetDeleteWarningsAsync(Path);
            if (!_prompts.ConfirmDelete(Name, Path, warnings))
            {
                SetMessage(string.Empty, false, MessageSource.None);
                return;
            }

            SetMessage("Moving to the Recycle Bin…", false, MessageSource.Action);
            var result = _remover.Remove(Path);
            if (!result.Success)
            {
                SetMessage(result.Summary, true, MessageSource.Action);
                return;
            }

            Removed?.Invoke(this, EventArgs.Empty);
        });
        return CurrentOperation;
    }

    private Task RunOperationAsync(string busyText, Func<Task<GitResult>> operation, string successText,
        MessageSource source = MessageSource.Action, bool invalidatesBranches = false) =>
        RunAsync(() => RunOperationBodyAsync(busyText, operation, successText, source, invalidatesBranches), source);

    /// <summary>The work of one operation, for code that already runs inside <see cref="RunAsync"/>.</summary>
    private async Task RunOperationBodyAsync(string busyText, Func<Task<GitResult>> operation, string successText,
        MessageSource source, bool invalidatesBranches)
    {
        if (!Directory.Exists(Path))
        {
            await LoadAsync();
            return;
        }

        SetMessage(busyText, false, source);
        var result = await operation();
        if (invalidatesBranches)
        {
            InvalidateBranches();
        }

        SetMessage(result.Success ? result.Note ?? successText : result.Summary, !result.Success, source);
        await LoadAsync();
    }

    /// <summary>
    /// Runs one operation on this row. Only one runs at a time: an operation asked for while another
    /// is in flight waits for it, in the order asked. IsBusy is true from the start of the first
    /// to the end of the last.
    /// </summary>
    /// <param name="source">What an unexpected error is about.</param>
    private Task RunAsync(Func<Task> work, MessageSource source = MessageSource.Action)
    {
        BeginBusy();
        var task = RunQueuedAsync(_tail, work, source);
        _tail = task;
        return task;
    }

    private async Task RunQueuedAsync(Task previous, Func<Task> work, MessageSource source)
    {
        try
        {
            await previous; // never faults: every queued operation catches its own errors
            await work();
        }
        catch (Exception ex)
        {
            if (source == MessageSource.Fetch)
            {
                ShowFetchProblem(ex.Message);
            }
            else
            {
                SetMessage(ex.Message, true, source);
            }
        }
        finally
        {
            EndBusy();
        }
    }

    private void BeginBusy()
    {
        lock (_busyGate)
        {
            _busyCount++;
            IsBusy = true;
        }
    }

    private void EndBusy()
    {
        lock (_busyGate)
        {
            _busyCount--;
            IsBusy = _busyCount > 0;
        }
    }

    private async Task LoadAsync()
    {
        if (!Directory.Exists(Path))
        {
            Status = null;
            InvalidateBranches();
            _allBranches = null;
            Branches = [];
            SetMessage(MissingFolderText, true, MessageSource.Load);
            return;
        }

        RepoStatus status;
        try
        {
            // Only git status: the full branch list is loaded when the dropdown opens (LoadBranchesAsync).
            status = await _git.GetStatusAsync(Path);
        }
        catch (GitException ex)
        {
            SetMessage(ex.Message, true, MessageSource.Load);
            return;
        }

        if (_messageSource == MessageSource.Load)
        {
            // The repository can be read again, so the old "can't read it" line no longer holds.
            SetMessage(string.Empty, false, MessageSource.None);
        }

        if (_status is not null && _status.Branch != status.Branch)
        {
            // Switched outside RepoDeck: the list may have changed too.
            InvalidateBranches();
        }

        Status = status;
        ShowBranches(status);
    }

    /// <summary>
    /// Loads the full branch list for the dropdown. Called when the dropdown opens. The list is kept
    /// until something that can change it (fetch, pull, push, switch, Refresh) has run. Read-only, and it
    /// doesn't mark the row busy, so the dropdown isn't disabled while it is open.
    /// </summary>
    public async Task LoadBranchesAsync()
    {
        if (IsBusy || !_branchesStale || _status is null || !Directory.Exists(Path))
        {
            return;
        }

        var version = _branchesVersion;
        IReadOnlyList<BranchOption> branches;
        try
        {
            branches = await _git.GetBranchesAsync(Path);
        }
        catch (GitException ex)
        {
            SetMessage(ex.Message, true, MessageSource.Load);
            return;
        }

        if (version != _branchesVersion || _status is null)
        {
            // Something that can change the list ran while this was loading; the next open loads it again.
            return;
        }

        _allBranches = branches;
        _branchesStale = false;
        ShowBranches(_status);
    }

    /// <summary>Puts the branch list and the selection in place: at least the current branch, plus the full list once loaded.</summary>
    private void ShowBranches(RepoStatus status)
    {
        var all = _allBranches ?? [];
        var current = status.IsDetached
            ? BranchOption.DetachedPlaceholder
            : all.FirstOrDefault(b => b.Kind == BranchKind.Local && b.LocalName == status.Branch)
              // A brand-new repository has a branch with no commits yet, so git lists no ref for it.
              ?? new BranchOption(status.Branch!, status.Branch!, null, BranchKind.Local);
        var branches = all.Contains(current) ? all : [current, .. all];

        _suppressSwitch = true;
        try
        {
            // List first, then the selection, so the dropdown finds the selected item in its list.
            Branches = branches;
            SelectedBranch = current;
        }
        finally
        {
            _suppressSwitch = false;
        }
    }

    /// <summary>
    /// The branch list may have changed. The last list stays on screen (so an open dropdown doesn't
    /// shrink) and is read again the next time the dropdown opens.
    /// </summary>
    private void InvalidateBranches()
    {
        _branchesVersion++;
        _branchesStale = true;
    }
}

public enum PullAllOutcome
{
    NothingToDo,
    Pulled,
    Skipped,
    Failed,

    /// <summary>The fetch before the pull failed, so RepoDeck doesn't know whether there is anything to pull.</summary>
    FetchFailed,

    /// <summary>The row was busy with something else (for example an open Commit window), so it wasn't checked.</summary>
    Busy,
}
