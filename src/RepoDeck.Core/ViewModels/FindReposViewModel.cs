using System.Collections.ObjectModel;
using System.ComponentModel;
using RepoDeck.Core.Scanning;

namespace RepoDeck.Core.ViewModels;

/// <summary>A drive or folder to search.</summary>
public sealed class SearchRoot(string path, bool isSelected) : ObservableObject
{
    private bool _isSelected = isSelected;

    public string Path { get; } = path;

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
}

/// <summary>One repository the search found.</summary>
public sealed class FoundRepository(string path, bool isTracked) : ObservableObject
{
    private bool _isSelected;

    public string Path { get; } = path;

    /// <summary>Already in RepoDeck's list, so there's nothing to add.</summary>
    public bool IsTracked { get; } = isTracked;

    public bool CanSelect => !IsTracked;

    public string Note => IsTracked ? "Already in your list" : string.Empty;

    public bool IsSelected
    {
        get => _isSelected || IsTracked;
        set
        {
            if (!IsTracked)
            {
                SetField(ref _isSelected, value);
            }
        }
    }
}

/// <summary>
/// The Find repos window: search chosen drives or folders in the background, then tick which
/// repositories to add. Nothing is added unless it is ticked.
/// </summary>
public sealed class FindReposViewModel : ObservableObject
{
    public delegate DiskScanResult ScanFunction(IReadOnlyList<string> roots, IProgress<DiskScanProgress> progress, CancellationToken cancellationToken);

    private readonly HashSet<string> _tracked;
    private readonly ScanFunction _scan;
    private CancellationTokenSource? _cancel;
    private bool _isScanning;
    private string _progressText = "Pick where to look, then press Search.";

    public FindReposViewModel(IEnumerable<string> roots, IEnumerable<string> tracked, ScanFunction? scan = null)
    {
        _tracked = new HashSet<string>(tracked.Select(RepoPaths.Normalize), RepoPaths.Comparer);
        _scan = scan ?? ((r, p, ct) => DiskScanner.Scan(r, p, ct));
        foreach (var root in roots)
        {
            AddRoot(root);
        }

        SearchCommand = new AsyncCommand(SearchAsync, () => !IsScanning && Roots.Any(r => r.IsSelected));
        StopCommand = new AsyncCommand(() => { Stop(); return Task.CompletedTask; }, () => IsScanning);
        TickAllNewCommand = new AsyncCommand(() => { TickAllNew(); return Task.CompletedTask; }, () => !IsScanning);
    }

    public ObservableCollection<SearchRoot> Roots { get; } = [];
    public ObservableCollection<FoundRepository> Results { get; } = [];

    public AsyncCommand SearchCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand TickAllNewCommand { get; }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetField(ref _isScanning, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                StopCommand.RaiseCanExecuteChanged();
                TickAllNewCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(CanAdd));
            }
        }
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetField(ref _progressText, value);
    }

    /// <summary>The repositories ticked to add (never ones already in the list).</summary>
    public IReadOnlyList<string> SelectedPaths =>
        Results.Where(r => r.IsSelected && !r.IsTracked).Select(r => r.Path).ToList();

    public int TickedCount => SelectedPaths.Count;

    public bool CanAdd => !IsScanning && TickedCount > 0;

    public string AddText => TickedCount == 1 ? "Add 1 repository" : $"Add {TickedCount} repositories";

    /// <summary>Adds a folder to search, ticked. Ignores one that is already there.</summary>
    public void AddRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Roots.Any(r => RepoPaths.Same(r.Path, path)))
        {
            return;
        }

        var root = new SearchRoot(path, true);
        root.PropertyChanged += (_, _) => SearchCommand?.RaiseCanExecuteChanged();
        Roots.Add(root);
        SearchCommand?.RaiseCanExecuteChanged();
    }

    public void Stop() => _cancel?.Cancel();

    public void TickAllNew()
    {
        foreach (var result in Results.Where(r => !r.IsTracked))
        {
            result.IsSelected = true;
        }
    }

    public async Task SearchAsync()
    {
        var roots = Roots.Where(r => r.IsSelected).Select(r => r.Path).ToList();
        if (IsScanning || roots.Count == 0)
        {
            return;
        }

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        IsScanning = true;
        ClearResults();
        ProgressText = "Searching…";
        var progress = new Progress<DiskScanProgress>(p =>
        {
            if (IsScanning && p.CurrentFolder.Length > 0)
            {
                ProgressText = $"Searching… {p.FoldersVisited:N0} folders, {p.Found} found. {p.CurrentFolder}";
            }
        });

        try
        {
            var result = await Task.Run(() => _scan(roots, progress, cancel.Token));
            foreach (var path in result.Found)
            {
                var item = new FoundRepository(path, _tracked.Contains(path));
                item.PropertyChanged += OnResultChanged;
                Results.Add(item);
            }

            var tracked = Results.Count(r => r.IsTracked);
            var summary = Results.Count == 0
                ? "No repositories found"
                : $"Found {Results.Count} {(Results.Count == 1 ? "repository" : "repositories")}"
                  + (tracked > 0 ? $", {tracked} already in your list" : string.Empty);
            ProgressText = result.Cancelled
                ? $"Stopped after {result.FoldersVisited:N0} folders. {summary} so far."
                : $"{summary}. Searched {result.FoldersVisited:N0} folders.";
        }
        finally
        {
            _cancel = null;
            IsScanning = false;
            RaiseTicked();
        }
    }

    private void OnResultChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FoundRepository.IsSelected))
        {
            RaiseTicked();
        }
    }

    private void RaiseTicked()
    {
        OnPropertyChanged(nameof(TickedCount));
        OnPropertyChanged(nameof(AddText));
        OnPropertyChanged(nameof(CanAdd));
    }

    private void ClearResults()
    {
        foreach (var result in Results)
        {
            result.PropertyChanged -= OnResultChanged;
        }

        Results.Clear();
        RaiseTicked();
    }
}
