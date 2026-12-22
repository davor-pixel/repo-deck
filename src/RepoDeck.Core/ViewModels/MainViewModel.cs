using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using RepoDeck.Core.Deleting;
using RepoDeck.Core.Git;
using RepoDeck.Core.GitHub;
using RepoDeck.Core.Scanning;
using RepoDeck.Core.Settings;

namespace RepoDeck.Core.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private const int MaxParallelGitCalls = 4;

    private readonly GitService _git;
    private readonly IUserPrompts _prompts;
    private readonly AppSettings _settings;
    private readonly string? _settingsPath;
    private readonly RepoRemover? _remover;
    private readonly GitHubRepoCache _gitHubCache;
    private readonly Func<IReadOnlyList<string>> _searchRoots;
    private string _statusText = string.Empty;
    private bool _isBusy;
    private bool _isFetching;
    private ConcurrentDictionary<RepoRowViewModel, byte>? _sweep;
    private bool _isCloning;
    private CancellationTokenSource? _cloneCancel;
    private DateTime _lastLocalRefresh = DateTime.MinValue;

    // The focus refresh that may still be running. It makes rows busy for a moment, so a fetch, Pull all
    // or Refresh started right after the window got focus waits for it instead of skipping those rows.
    private Task _localRefresh = Task.CompletedTask;
    private string _filterText = string.Empty;
    private string[] _filterWords = [];
    private bool _needsAttentionOnly;

    /// <param name="recycler">Moves deleted folders to the Recycle Bin. Without it Delete is unavailable.</param>
    /// <param name="gitHub">Lists your GitHub repositories in the Clone window. Optional.</param>
    /// <param name="searchRoots">Drives offered in Find repos. Defaults to the PC's fixed drives.</param>
    public MainViewModel(GitService git, IUserPrompts prompts, AppSettings settings, string? settingsPath,
        IFolderRecycler? recycler = null, GitHubCli? gitHub = null, Func<IReadOnlyList<string>>? searchRoots = null)
    {
        _git = git;
        _prompts = prompts;
        _settings = settings;
        _settingsPath = settingsPath;
        _gitHubCache = new GitHubRepoCache(ct =>
            gitHub is null ? Task.FromResult(GitHubListResult.NotAvailable) : gitHub.ListRepositoriesAsync(ct));
        _searchRoots = searchRoots ?? DiskScanner.FixedDrives;
        _remover = recycler is null ? null : new RepoRemover(() => _settings.Repositories ?? [], recycler);
        Features = new FeatureToggles(settings);
        Features.PropertyChanged += (_, e) => OnFeaturesChanged(e.PropertyName);
        FetchAllCommand = new AsyncCommand(FetchAllAsync, () => !IsBusy && !IsFetching);
        RefreshCommand = new AsyncCommand(RefreshAsync, () => !IsBusy);
        ChangeCloneFolderCommand = new AsyncCommand(ChangeCloneFolderAsync, () => !IsBusy);
        CloneCommand = new AsyncCommand(CloneAsync, () => !IsBusy && Features.ShowClone);
        CancelCloneCommand = new AsyncCommand(CancelCloneAsync, () => IsCloning);
        PullAllCommand = new AsyncCommand(PullAllAsync, () => !IsBusy && !IsFetching && Features.ShowPullAll);
        AddFolderCommand = new AsyncCommand(AddFolderAsync, () => !IsBusy);
        FindReposCommand = new AsyncCommand(FindReposAsync, () => !IsBusy);
        AddGroupCommand = new AsyncCommand(AddGroupAsync);
        ClearFilterCommand = new AsyncCommand(() =>
        {
            ClearFilter();
            return Task.CompletedTask;
        });
    }

    /// <summary>The settings menu switches.</summary>
    public FeatureToggles Features { get; }

    public ObservableCollection<RepoRowViewModel> Repos { get; } = [];

    /// <summary>The same rows in collapsible groups, sorted by group name.</summary>
    public ObservableCollection<RepoGroupViewModel> Groups { get; } = [];

    /// <summary>True when the list has at least one repository.</summary>
    public bool HasRepos => Repos.Count > 0;

    /// <summary>
    /// What you typed in the filter box. Words are separated by spaces and all must match a repository's
    /// name, folder path or branch. The filter only changes what is shown: Fetch all, Pull all and
    /// Refresh still work on every repository. Not saved.
    /// </summary>
    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetField(ref _filterText, value ?? string.Empty))
            {
                _filterWords = _filterText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                ApplyFilter();
            }
        }
    }

    /// <summary>Show only repositories that are behind, ahead, have changes or show an error. Not saved.</summary>
    public bool NeedsAttentionOnly
    {
        get => _needsAttentionOnly;
        set
        {
            if (SetField(ref _needsAttentionOnly, value))
            {
                ApplyFilter();
            }
        }
    }

    /// <summary>True while the text or the Needs attention switch is narrowing the list.</summary>
    public bool IsFiltering => _needsAttentionOnly || _filterWords.Length > 0;

    /// <summary>How many repositories need attention, whatever the filter shows.</summary>
    public int AttentionCount => Repos.Count(r => r.NeedsAttention);

    /// <summary>How many repositories the filter lets through.</summary>
    public int VisibleCount => Repos.Count(r => r.IsVisible);

    /// <summary>The count next to the title: "7 of 40" while filtering, the plain count otherwise.</summary>
    public string RepoCountText => IsFiltering
        ? $"{VisibleCount} of {Repos.Count}"
        : Repos.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>There are repositories, but the filter hides all of them.</summary>
    public bool HasNoMatches => HasRepos && IsFiltering && VisibleCount == 0;

    /// <summary>Empties the filter box and switches Needs attention off.</summary>
    public AsyncCommand ClearFilterCommand { get; }

    private void ClearFilter()
    {
        FilterText = string.Empty;
        NeedsAttentionOnly = false;
    }

    /// <summary>Sets IsVisible on every row and tells the groups and the window. Rows are never recreated.</summary>
    private void ApplyFilter()
    {
        foreach (var row in Repos)
        {
            ApplyFilter(row);
        }

        foreach (var group in Groups)
        {
            group.FilterActive = IsFiltering;
        }

        RaiseFilterState();
    }

    private void ApplyFilter(RepoRowViewModel row) =>
        row.IsVisible = (!_needsAttentionOnly || row.NeedsAttention) && row.MatchesWords(_filterWords);

    private void RaiseFilterState()
    {
        OnPropertyChanged(nameof(IsFiltering));
        OnPropertyChanged(nameof(AttentionCount));
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(RepoCountText));
        OnPropertyChanged(nameof(HasNoMatches));
    }

    private void OnRowFilterRelevantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is RepoRowViewModel row
            && e.PropertyName is nameof(RepoRowViewModel.NeedsAttention) or nameof(RepoRowViewModel.Name)
                or nameof(RepoRowViewModel.BranchName) or null)
        {
            ApplyFilter(row);
            RaiseFilterState();
        }
    }

    public AsyncCommand FetchAllCommand { get; }
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand ChangeCloneFolderCommand { get; }
    public AsyncCommand CloneCommand { get; }
    public AsyncCommand PullAllCommand { get; }
    public AsyncCommand AddFolderCommand { get; }
    public AsyncCommand FindReposCommand { get; }

    /// <summary>Adds one of your own groups (My groups view).</summary>
    public AsyncCommand AddGroupCommand { get; }

    /// <summary>Where Clone puts new repositories.</summary>
    public string CloneFolder => _settings.RootFolder;

    public string CloneFolderText => $"Clone folder: {CloneFolder}…";

    /// <summary>The saved list, as full paths.</summary>
    public IReadOnlyList<string> TrackedRepositories => _settings.Repositories ?? [];

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    /// <summary>True while a clone is running; the window shows a Cancel button then.</summary>
    public bool IsCloning
    {
        get => _isCloning;
        private set
        {
            if (SetField(ref _isCloning, value))
            {
                CancelCloneCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Stops the running clone and removes the folder it started.</summary>
    public AsyncCommand CancelCloneCommand { get; }

    private Task CancelCloneAsync()
    {
        try
        {
            _cloneCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The clone just finished.
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// True while a fetch of all repositories runs. Only Fetch all, Pull all and the background fetch
    /// wait for it; adding, cloning and refreshing can go on.
    /// </summary>
    public bool IsFetching
    {
        get => _isFetching;
        private set
        {
            if (SetField(ref _isFetching, value))
            {
                FetchAllCommand.RaiseCanExecuteChanged();
                PullAllCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// True while the list is being changed or Pull all runs (refresh, add, find, clone, pull).
    /// Only one of these runs at a time. A fetch does not set it.
    /// </summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                FetchAllCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                ChangeCloneFolderCommand.RaiseCanExecuteChanged();
                CloneCommand.RaiseCanExecuteChanged();
                PullAllCommand.RaiseCanExecuteChanged();
                AddFolderCommand.RaiseCanExecuteChanged();
                FindReposCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Called once when the window opens.</summary>
    public async Task InitializeAsync()
    {
        await SeedListIfNeededAsync();
        await RefreshAsync();
        if (Features.AutoFetch && Repos.Count > 0)
        {
            await FetchAllAsync();
        }
    }

    /// <summary>
    /// The first time RepoDeck runs, its list is filled from the repositories in the clone folder.
    /// After that the list only changes when you add or remove repositories.
    /// </summary>
    private async Task SeedListIfNeededAsync()
    {
        if (_settings.Repositories is not null)
        {
            return;
        }

        var root = _settings.RootFolder;
        if (!Directory.Exists(root))
        {
            // Try again next time, in case the folder appears.
            return;
        }

        var depth = _settings.ScanDepth;
        var found = await Task.Run(() => RepoScanner.FindRepositories(root, depth));
        _settings.Repositories = found.Select(RepoPaths.Normalize).ToList();
        SaveSettings();
    }

    /// <summary>
    /// Brings the rows in line with the saved list and reads their status (no network).
    /// Old result lines are cleared on idle rows; a row in the middle of something is left alone.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await RefreshRowsAsync(keepResults: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The caller holds IsBusy. Rows that the running fetch covers are left to the fetch, which
    /// reads them again when it is done; new rows and the rest are read now.
    /// </summary>
    /// <param name="keepResults">Idle rows keep their last result line (used after repositories were added).</param>
    private async Task RefreshRowsAsync(bool keepResults)
    {
        await _localRefresh;
        ReconcileRows();
        await ForEachRowAsync(r => r.IsBusy || (_sweep?.ContainsKey(r) ?? false)
            ? Task.CompletedTask
            : r.RefreshAsync(keepResults));
        _lastLocalRefresh = DateTime.UtcNow;
        if (!IsFetching)
        {
            // While a fetch runs, "Fetching…" is still true; the fetch writes the final text.
            StatusText = CountText();
        }
    }

    /// <summary>Fetches every repository, then refreshes the rows.</summary>
    public Task FetchAllAsync() => IsBusy ? Task.CompletedTask : FetchRowsAsync(keepRowResults: false, showResult: true);

    /// <param name="keepRowResults">
    /// For the background fetch: rows keep their last result, and only fetch problems are shown.
    /// </param>
    /// <param name="showResult">False for Pull all, which writes its own final text.</param>
    /// <returns>The rows that were busy with something else and so were not fetched.</returns>
    private async Task<IReadOnlyCollection<RepoRowViewModel>> FetchRowsAsync(bool keepRowResults, bool showResult)
    {
        if (IsFetching)
        {
            return [];
        }

        var rows = Repos.ToList();
        var sweep = new ConcurrentDictionary<RepoRowViewModel, byte>(rows.Select(r => KeyValuePair.Create(r, (byte)0)));
        var fetched = new ConcurrentBag<RepoRowViewModel>();
        var busyRows = new ConcurrentBag<RepoRowViewModel>();
        _sweep = sweep;
        IsFetching = true;
        try
        {
            var fetching = $"Fetching {rows.Count} {(rows.Count == 1 ? "repository" : "repositories")}…";
            StatusText = fetching;
            await _localRefresh;
            await ForEachRowAsync(rows, r =>
            {
                if (!sweep.ContainsKey(r))
                {
                    // Removed from the list while waiting its turn.
                    return Task.CompletedTask;
                }

                // A row that is in the middle of something else is not fetched (it is not started twice),
                // and the fetch doesn't wait for it: it may be sitting behind an open Commit window.
                if (r.IsBusy)
                {
                    busyRows.Add(r);
                    return Task.CompletedTask;
                }

                fetched.Add(r);
                return r.FetchAsync(keepRowResults);
            });
            _lastLocalRefresh = DateTime.UtcNow;

            // "Fetching…" must not stay on screen. Write the final line, unless a refresh, add or clone is
            // running and has put its own text there. One that is only showing a window hasn't, and if you
            // cancel that window it never writes anything.
            if (showResult && (!IsBusy || StatusText == fetching))
            {
                var done = fetched.Where(sweep.ContainsKey).ToList();
                var failed = done.Count(r => r.CouldNotFetch);
                var busy = busyRows.Count(sweep.ContainsKey);
                var time = DateTime.Now.ToString("HH:mm");
                StatusText = failed == 0 && busy == 0
                    ? $"Fetched {done.Count} at {time}"
                    : $"Fetched at {time}"
                        + (failed > 0 ? $"; {failed} failed (see the red rows)" : string.Empty)
                        + (busy > 0 ? $"; {busy} busy, not fetched" : string.Empty);
            }
        }
        finally
        {
            _sweep = null;
            IsFetching = false;
        }

        return busyRows.ToList();
    }

    /// <summary>
    /// Re-reads local status of idle rows (no network), at most every few seconds.
    /// The window calls this when it gets focus, so edits made in other tools show up.
    /// </summary>
    public async Task RefreshLocalAsync()
    {
        // A running fetch reads every row again when it is done, so there is nothing to do then.
        if (IsBusy || IsFetching || DateTime.UtcNow - _lastLocalRefresh < TimeSpan.FromSeconds(3))
        {
            return;
        }

        _lastLocalRefresh = DateTime.UtcNow;
        // Rows keep their last result, so a failed pull or a skip reason is still there to read.
        var refresh = ForEachRowAsync(r => r.IsBusy ? Task.CompletedTask : r.RefreshAsync(keepResult: true));
        _localRefresh = refresh;
        await refresh;
    }

    /// <summary>
    /// Fetches everything, then fast-forwards each repository that is behind and safe to pull.
    /// The rest are left alone with the reason on their row.
    /// </summary>
    public async Task PullAllAsync()
    {
        if (IsBusy || IsFetching)
        {
            return;
        }

        // Busy for the whole run, the fetch included, so nothing else starts in between.
        IsBusy = true;
        try
        {
            var notFetched = await FetchRowsAsync(keepRowResults: false, showResult: false);
            StatusText = "Pulling repositories that are behind…";
            var outcomes = new List<PullAllOutcome>();
            foreach (var row in Repos.ToList())
            {
                if (!Repos.Contains(row))
                {
                    // Removed from the list while the others were being pulled.
                    continue;
                }

                // A row the fetch skipped because it was busy has old numbers, so it isn't judged on them.
                outcomes.Add(notFetched.Contains(row) ? PullAllOutcome.Busy : await row.PullIfSafeAsync());
            }

            var pulled = outcomes.Count(o => o == PullAllOutcome.Pulled);
            var skipped = outcomes.Count(o => o == PullAllOutcome.Skipped);
            var failed = outcomes.Count(o => o == PullAllOutcome.Failed);
            var fetchFailed = outcomes.Count(o => o == PullAllOutcome.FetchFailed);
            var busy = outcomes.Count(o => o == PullAllOutcome.Busy);
            var time = $"({DateTime.Now:HH:mm})";
            if (pulled + skipped + failed + fetchFailed + busy == 0)
            {
                StatusText = $"Everything is up to date {time}";
            }
            else if (pulled + skipped + failed + busy == 0)
            {
                // Nothing could be checked, so don't claim anything is up to date.
                StatusText = fetchFailed == Repos.Count
                    ? $"Couldn't fetch any repository, so nothing was pulled. See the red rows. {time}"
                    : $"Nothing to pull, but {fetchFailed} couldn't be fetched (see the red rows) {time}";
            }
            else
            {
                StatusText = $"Pulled {pulled}, skipped {skipped}"
                    + (failed > 0 ? $", {failed} failed" : string.Empty)
                    + (fetchFailed > 0 ? $", {fetchFailed} couldn't be fetched" : string.Empty)
                    + (busy > 0 ? $", {busy} busy, not checked" : string.Empty)
                    + (failed + fetchFailed > 0 ? " (see the red rows)" : string.Empty)
                    + $" {time}";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Called by the window's timer. Fetches in the background when auto-fetch is on and the
    /// app isn't already doing something.
    /// </summary>
    public async Task AutoFetchTickAsync()
    {
        if (!Features.AutoFetch || IsBusy || IsFetching || Repos.Count == 0)
        {
            return;
        }

        await FetchRowsAsync(keepRowResults: true, showResult: true);
    }

    /// <summary>
    /// Adds repositories to the saved list, skipping ones already there.
    /// Returns how many were new.
    /// </summary>
    public async Task<int> AddRepositoriesAsync(IEnumerable<string> paths)
    {
        if (IsBusy)
        {
            // Called by Add folder, Find repos or Clone, which already hold IsBusy.
            return await AddToListAsync(paths);
        }

        IsBusy = true;
        try
        {
            return await AddToListAsync(paths);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<int> AddToListAsync(IEnumerable<string> paths)
    {
        var list = _settings.Repositories ??= [];
        var added = 0;
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(RepoPaths.Normalize))
        {
            if (!list.Contains(path, RepoPaths.Comparer))
            {
                list.Add(path);
                added++;
            }
        }

        if (added > 0)
        {
            SaveSettings();
            await RefreshRowsAsync(keepResults: true);
        }

        return added;
    }

    /// <summary>Asks for one folder and adds the repository it belongs to.</summary>
    public async Task AddFolderAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await AddFolderCoreAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task AddFolderCoreAsync()
    {
        var folder = _prompts.PickFolder(CloneFolder, "Pick a Git repository to add");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        var (topLevel, error) = await _git.GetTopLevelAsync(folder);
        if (topLevel is null)
        {
            _prompts.ShowError(error is null
                ? $"{folder} isn't a Git repository, so it wasn't added.\n\nPick the folder that holds the .git folder. To add every repository inside a big folder, use Find repos."
                : $"Couldn't read {folder}.\n\n{error}");
            return;
        }

        if (TrackedRepositories.Contains(topLevel, RepoPaths.Comparer))
        {
            StatusText = $"{topLevel} is already in your list.";
            return;
        }

        await AddRepositoriesAsync([topLevel]);
        StatusText = $"Added {topLevel}";
    }

    /// <summary>Opens the Find repos window and adds what the user ticks.</summary>
    public async Task FindReposAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await FindReposCoreAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task FindReposCoreAsync()
    {
        var search = new FindReposViewModel(_searchRoots(), TrackedRepositories);
        var chosen = _prompts.FindRepositories(search);
        if (chosen is null || chosen.Count == 0)
        {
            return;
        }

        var added = await AddRepositoriesAsync(chosen);
        StatusText = added == 1 ? "Added 1 repository" : $"Added {added} repositories";
    }

    /// <summary>Stops showing a repository. The folder on disk is not touched.</summary>
    public void RemoveFromList(RepoRowViewModel row)
    {
        _settings.Repositories?.RemoveAll(p => RepoPaths.Same(p, row.Path));
        RemoveFromCustomGroups(row.Path);
        SaveSettings();
        DropRow(row);
        StatusText = $"Removed {row.Name} from the list. The folder is still at {row.Path}.";
    }

    /// <summary>Asks which repository to clone, clones it into the clone folder and adds it to the list.</summary>
    public async Task CloneAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await CloneCoreAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CloneCoreAsync()
    {
        var request = _prompts.AskCloneDetails(CloneFolder, LoadGitHubReposAsync);
        if (request is null)
        {
            return;
        }

        GitResult result;
        string path;
        using var cancel = new CancellationTokenSource();
        _cloneCancel = cancel;
        IsCloning = true;
        try
        {
            StatusText = $"Cloning {request.Url} into {request.FolderName}…";
            (result, path) = await _git.CloneAsync(request.Url, CloneFolder, request.FolderName, cancel.Token);
        }
        finally
        {
            IsCloning = false;
            _cloneCancel = null;
        }

        if (!result.Success && cancel.IsCancellationRequested)
        {
            // The clone was cancelled on purpose: no error dialog. The result says whether anything was left.
            StatusText = result.Summary;
            return;
        }

        if (!result.Success)
        {
            StatusText = $"Clone failed: {result.Summary}";
            _prompts.ShowError($"Couldn't clone {request.Url}.\n\n{result.Summary}");
            return;
        }

        await AddRepositoriesAsync([path]);
        StatusText = $"Cloned {request.FolderName} into {CloneFolder}";
        Repos.FirstOrDefault(r => RepoPaths.Same(r.Path, path))?.MarkCloned();
    }

    private Task<GitHubListResult> LoadGitHubReposAsync(bool forceReload, CancellationToken cancellationToken) =>
        _gitHubCache.GetAsync(forceReload, cancellationToken);

    private Task ChangeCloneFolderAsync()
    {
        var folder = _prompts.PickFolder(CloneFolder, "Folder for new clones");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            _settings.RootFolder = RepoPaths.Normalize(folder);
            SaveSettings();
            OnPropertyChanged(nameof(CloneFolder));
            OnPropertyChanged(nameof(CloneFolderText));
            StatusText = $"New clones go to {CloneFolder}";
        }

        return Task.CompletedTask;
    }

    private string CountText()
    {
        if (Repos.Count > 0)
        {
            var missing = Repos.Count(r => r.IsError);
            return $"{Repos.Count} {(Repos.Count == 1 ? "repository" : "repositories")}"
                + (missing > 0 ? $", {missing} with a problem (see the red rows)" : string.Empty);
        }

        return _settings.Repositories is null
            ? $"Folder {CloneFolder} doesn't exist yet. Use Add folder, Find repos or Clone to add repositories (Clone creates the folder)."
            : "No repositories in your list yet. Use Add folder, Find repos or Clone.";
    }

    /// <summary>Your own groups, in the order shown.</summary>
    public IReadOnlyList<string> CustomGroupNames => (_settings.CustomGroups ?? []).Select(g => g.Name).ToList();

    /// <summary>The name of your group that holds the repository, or null when it is ungrouped.</summary>
    public string? CustomGroupOf(string repoPath) => FindCustomGroup(repoPath)?.Name;

    /// <summary>Adds an empty group at the end of My groups. Returns false when the name is taken or blank.</summary>
    public bool AddGroup(string name)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            return false;
        }

        if (RepoGrouping.NameComparer.Equals(name, RepoGrouping.UngroupedName) || CustomGroupNamed(name) is not null)
        {
            StatusText = $"There is already a group called {name}.";
            return false;
        }

        (_settings.CustomGroups ??= []).Add(new CustomGroup { Name = name });
        SaveSettings();
        Regroup();
        StatusText = $"Added the group {name}. Drag repositories into it.";
        return true;
    }

    /// <summary>
    /// Puts a repository in one of your groups, before <paramref name="before"/> or at the end.
    /// An empty name, or Ungrouped, takes it out of every group. A new name makes a new group.
    /// Only RepoDeck's settings change; the folder stays where it is.
    /// </summary>
    public void MoveToGroup(RepoRowViewModel row, string groupName, RepoRowViewModel? before = null)
    {
        groupName = groupName.Trim();
        var path = RepoPaths.Normalize(row.Path);
        RemoveFromCustomGroups(path);

        string shownIn;
        if (groupName.Length == 0 || RepoGrouping.NameComparer.Equals(groupName, RepoGrouping.UngroupedName))
        {
            shownIn = RepoGrouping.UngroupedName;
        }
        else
        {
            var target = CustomGroupNamed(groupName);
            if (target is null)
            {
                target = new CustomGroup { Name = groupName };
                (_settings.CustomGroups ??= []).Add(target);
            }

            var at = before is null || ReferenceEquals(before, row)
                ? -1
                : target.Repositories.FindIndex(p => RepoPaths.Same(p, before.Path));
            if (at < 0)
            {
                target.Repositories.Add(path);
            }
            else
            {
                target.Repositories.Insert(at, path);
            }

            shownIn = target.Name;
        }

        SaveSettings();
        Regroup();
        var group = Groups.FirstOrDefault(g => g.AcceptsDrops && RepoGrouping.NameComparer.Equals(g.Name, shownIn));
        if (group is not null)
        {
            group.IsExpanded = true;
        }

        StatusText = $"Moved {row.Name} to {shownIn}";
    }

    /// <summary>Moves a repository dropped on a group, before the card it was dropped on (or at the end).</summary>
    public void MoveRepository(RepoRowViewModel row, RepoGroupViewModel target, RepoRowViewModel? before = null)
    {
        if (target.IsCustom)
        {
            MoveToGroup(row, target.Name, before);
        }
        else if (target.IsUngrouped)
        {
            MoveToGroup(row, string.Empty);
        }
    }

    /// <summary>Renames one of your groups. A name that is already taken merges the two groups.</summary>
    public void RenameGroup(RepoGroupViewModel group, string newName)
    {
        newName = newName.Trim();
        var current = CustomGroupNamed(group.Name);
        if (current is null || newName.Length == 0 || newName == current.Name
            || RepoGrouping.NameComparer.Equals(newName, RepoGrouping.UngroupedName))
        {
            return;
        }

        var other = CustomGroupNamed(newName);
        if (other is not null && !ReferenceEquals(other, current))
        {
            other.Repositories.AddRange(current.Repositories);
            _settings.CustomGroups!.Remove(current);
            StatusText = $"Moved everything from {group.Name} into {other.Name}";
        }
        else
        {
            current.Name = newName;
            StatusText = $"Renamed {group.Name} to {newName}";
        }

        var collapsed = _settings.CollapsedCustomGroups;
        if (collapsed is not null && collapsed.RemoveAll(n => RepoGrouping.NameComparer.Equals(n, group.Name)) > 0
            && !collapsed.Contains(newName, RepoGrouping.NameComparer))
        {
            collapsed.Add(newName);
        }

        SaveSettings();
        Regroup();
    }

    /// <summary>Deletes one of your groups. Its repositories go to Ungrouped; no folder is touched.</summary>
    public void DeleteGroup(RepoGroupViewModel group)
    {
        var current = CustomGroupNamed(group.Name);
        if (current is null)
        {
            return;
        }

        _settings.CustomGroups!.Remove(current);
        _settings.CollapsedCustomGroups?.RemoveAll(n => RepoGrouping.NameComparer.Equals(n, group.Name));
        SaveSettings();
        Regroup();
        StatusText = group.Count == 0
            ? $"Deleted the group {group.Name}"
            : $"Deleted the group {group.Name}. Its {group.Count} {(group.Count == 1 ? "repository is" : "repositories are")} now in {RepoGrouping.UngroupedName}.";
    }

    private Task AddGroupAsync()
    {
        var name = _prompts.AskGroupName("New group", string.Empty, CustomGroupNames, offerUngrouped: false);
        if (!string.IsNullOrWhiteSpace(name) && AddGroup(name))
        {
            Features.View = RepoView.Custom;
        }

        return Task.CompletedTask;
    }

    private CustomGroup? FindCustomGroup(string repoPath) =>
        (_settings.CustomGroups ?? []).FirstOrDefault(g => g.Repositories.Any(p => RepoPaths.Same(p, repoPath)));

    private CustomGroup? CustomGroupNamed(string name) =>
        (_settings.CustomGroups ?? []).FirstOrDefault(g => RepoGrouping.NameComparer.Equals(g.Name, name.Trim()));

    private void RemoveFromCustomGroups(string repoPath)
    {
        foreach (var group in _settings.CustomGroups ?? [])
        {
            group.Repositories.RemoveAll(p => RepoPaths.Same(p, repoPath));
        }
    }

    private void OnMoveToGroupRequested(object? sender, EventArgs e)
    {
        if (sender is not RepoRowViewModel row)
        {
            return;
        }

        var current = CustomGroupOf(row.Path);
        var answer = _prompts.AskGroupName($"Move {row.Name} to a group", current ?? string.Empty, CustomGroupNames,
            offerUngrouped: current is not null);
        if (answer is not null)
        {
            MoveToGroup(row, answer);
        }
    }

    private void OnRenameGroupRequested(object? sender, EventArgs e)
    {
        if (sender is not RepoGroupViewModel group || !group.IsCustom)
        {
            return;
        }

        var answer = _prompts.AskGroupName($"Rename {group.Name}", group.Name, CustomGroupNames, offerUngrouped: false);
        if (!string.IsNullOrWhiteSpace(answer))
        {
            RenameGroup(group, answer);
        }
    }

    private void OnDeleteGroupRequested(object? sender, EventArgs e)
    {
        if (sender is RepoGroupViewModel { IsCustom: true } group)
        {
            DeleteGroup(group);
        }
    }

    private List<string>? CollapsedForView => Features.View == RepoView.Custom
        ? _settings.CollapsedCustomGroups
        : _settings.CollapsedFolderGroups;

    private void OnGroupExpandedChanged(object? sender, EventArgs e)
    {
        if (sender is not RepoGroupViewModel group)
        {
            return;
        }

        var collapsed = CollapsedForView ?? [];
        collapsed.RemoveAll(n => RepoGrouping.NameComparer.Equals(n, group.Name));
        if (!group.IsExpanded)
        {
            collapsed.Add(group.Name);
        }

        var stored = collapsed.Count == 0 ? null : collapsed;
        if (Features.View == RepoView.Custom)
        {
            _settings.CollapsedCustomGroups = stored;
        }
        else
        {
            _settings.CollapsedFolderGroups = stored;
        }

        SaveSettings();
    }

    /// <summary>Rebuilds the groups for the current view from the rows. No Git calls.</summary>
    private void Regroup()
    {
        foreach (var old in Groups)
        {
            old.ExpandedChanged -= OnGroupExpandedChanged;
            old.RenameRequested -= OnRenameGroupRequested;
            old.DeleteRequested -= OnDeleteGroupRequested;
            old.Detach();
        }

        Groups.Clear();
        var collapsed = CollapsedForView ?? [];
        bool Open(string name) => !collapsed.Contains(name, RepoGrouping.NameComparer);

        if (Features.View == RepoView.Folder)
        {
            foreach (var rows in Repos
                         .GroupBy(r => RepoGrouping.DefaultGroup(r.Path), RepoGrouping.NameComparer)
                         .OrderBy(g => g.Key, RepoGrouping.NameComparer))
            {
                AddGroupRow(new RepoGroupViewModel(rows.Key, rows, Open(rows.Key), RepoGroupKind.Folder));
            }
        }
        else if (Features.View == RepoView.Custom)
        {
            var placed = new HashSet<RepoRowViewModel>();
            foreach (var custom in _settings.CustomGroups ?? [])
            {
                var rows = custom.Repositories
                    .Select(p => Repos.FirstOrDefault(r => RepoPaths.Same(r.Path, p)))
                    .OfType<RepoRowViewModel>()
                    .Where(placed.Add)
                    .ToList();
                AddGroupRow(new RepoGroupViewModel(custom.Name, rows, Open(custom.Name), RepoGroupKind.Custom));
            }

            var ungrouped = Repos.Where(r => !placed.Contains(r)).ToList();
            AddGroupRow(new RepoGroupViewModel(RepoGrouping.UngroupedName, ungrouped,
                Open(RepoGrouping.UngroupedName), RepoGroupKind.Ungrouped));
        }

        OnPropertyChanged(nameof(HasRepos));
        RaiseFilterState();
    }

    private void AddGroupRow(RepoGroupViewModel group)
    {
        group.FilterActive = IsFiltering;
        group.ExpandedChanged += OnGroupExpandedChanged;
        group.RenameRequested += OnRenameGroupRequested;
        group.DeleteRequested += OnDeleteGroupRequested;
        Groups.Add(group);
    }

    /// <summary>
    /// Makes the rows match the saved list without replacing rows that are still in it: a row keeps its
    /// result line and any running operation. New paths get new rows, removed paths lose theirs,
    /// the order is by display name, and the groups are rebuilt from the rows.
    /// </summary>
    private void ReconcileRows()
    {
        var paths = TrackedRepositories.Distinct(RepoPaths.Comparer).ToList();
        var names = RepoPaths.DisplayNames(CloneFolder, paths);
        var wanted = paths.OrderBy(p => names[p], StringComparer.OrdinalIgnoreCase).ToList();
        var wantedSet = wanted.ToHashSet(RepoPaths.Comparer);

        foreach (var row in Repos.Where(r => !wantedSet.Contains(r.Path)).ToList())
        {
            DropRow(row);
        }

        var existing = Repos.ToDictionary(r => r.Path, RepoPaths.Comparer);
        for (var i = 0; i < wanted.Count; i++)
        {
            var path = wanted[i];
            if (existing.TryGetValue(path, out var row))
            {
                row.Name = names[path];
                if (!ReferenceEquals(Repos[i], row))
                {
                    Repos.Move(Repos.IndexOf(row), i);
                }
            }
            else
            {
                row = new RepoRowViewModel(path, names[path], _git, _prompts, Features, _remover);
                row.PropertyChanged += OnRowFilterRelevantChanged;
                ApplyFilter(row);
                row.Removed += OnRowDeleted;
                row.RemoveFromListRequested += OnRemoveFromListRequested;
                row.MoveToGroupRequested += OnMoveToGroupRequested;
                Repos.Insert(i, row);
            }
        }

        Regroup();
    }

    private void OnRowDeleted(object? sender, EventArgs e)
    {
        if (sender is RepoRowViewModel row)
        {
            _settings.Repositories?.RemoveAll(p => RepoPaths.Same(p, row.Path));
            RemoveFromCustomGroups(row.Path);
            SaveSettings();
            DropRow(row);
            StatusText = $"Moved {row.Name} to the Recycle Bin. Nothing was changed on GitHub.";
        }
    }

    private void OnRemoveFromListRequested(object? sender, EventArgs e)
    {
        if (sender is RepoRowViewModel row)
        {
            RemoveFromList(row);
        }
    }

    private void DropRow(RepoRowViewModel row)
    {
        row.PropertyChanged -= OnRowFilterRelevantChanged;
        row.Removed -= OnRowDeleted;
        row.RemoveFromListRequested -= OnRemoveFromListRequested;
        row.MoveToGroupRequested -= OnMoveToGroupRequested;
        row.Detach();
        _sweep?.TryRemove(row, out _);
        Repos.Remove(row);
        foreach (var group in Groups.Where(g => g.RemoveRow(row)).ToList())
        {
            if (group.Count == 0 && group.Kind == RepoGroupKind.Folder)
            {
                Regroup();
                break;
            }
        }

        OnPropertyChanged(nameof(HasRepos));
        RaiseFilterState();
    }

    private void OnFeaturesChanged(string? propertyName)
    {
        if (propertyName == nameof(FeatureToggles.View))
        {
            Regroup();
        }

        CloneCommand.RaiseCanExecuteChanged();
        PullAllCommand.RaiseCanExecuteChanged();
        Features.CopyTo(_settings);
        SaveSettings();
    }

    private void SaveSettings()
    {
        if (_settingsPath is null)
        {
            return;
        }

        try
        {
            _settings.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't save settings: {ex.Message}";
        }
    }

    /// <summary>Remembers where the window was (its normal bounds) and saves; never throws.</summary>
    public void SaveWindowPlacement(WindowBounds normalBounds, bool maximized)
    {
        if (!normalBounds.IsUsable)
        {
            return;
        }

        _settings.WindowLeft = normalBounds.Left;
        _settings.WindowTop = normalBounds.Top;
        _settings.WindowWidth = normalBounds.Width;
        _settings.WindowHeight = normalBounds.Height;
        _settings.WindowMaximized = maximized;
        SaveSettings();
    }

    private Task ForEachRowAsync(Func<RepoRowViewModel, Task> action) => ForEachRowAsync(Repos.ToList(), action);

    /// <summary>Works on a snapshot of the rows, so the list can change while this runs.</summary>
    private async Task ForEachRowAsync(IReadOnlyList<RepoRowViewModel> rows, Func<RepoRowViewModel, Task> action)
    {
        using var gate = new SemaphoreSlim(MaxParallelGitCalls);
        var tasks = rows.Select(async row =>
        {
            await gate.WaitAsync();
            try
            {
                await action(row);
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks);
    }
}
