using System.Collections.ObjectModel;
using System.ComponentModel;

namespace RepoDeck.Core.ViewModels;

/// <summary>A collapsible group of rows, such as all the repositories in one folder.</summary>
public sealed class RepoGroupViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _filterActive;

    public RepoGroupViewModel(string name, IEnumerable<RepoRowViewModel> rows, bool isExpanded, RepoGroupKind kind = RepoGroupKind.Folder)
    {
        Name = name;
        Kind = kind;
        _isExpanded = isExpanded;
        foreach (var row in rows)
        {
            Rows.Add(row);
            row.PropertyChanged += OnRowChanged;
        }

        ToggleCommand = new AsyncCommand(() =>
        {
            IsExpanded = !IsExpanded;
            return Task.CompletedTask;
        });
        RenameCommand = new AsyncCommand(() =>
        {
            RenameRequested?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }, () => IsCustom);
        DeleteCommand = new AsyncCommand(() =>
        {
            DeleteRequested?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }, () => IsCustom);
    }

    /// <summary>Raised when the user asks to delete the group. Its repositories go to Ungrouped.</summary>
    public event EventHandler? DeleteRequested;

    public AsyncCommand DeleteCommand { get; }

    public RepoGroupKind Kind { get; }

    /// <summary>One of your own groups: it can be renamed and deleted.</summary>
    public bool IsCustom => Kind == RepoGroupKind.Custom;

    /// <summary>The Ungrouped section of My groups.</summary>
    public bool IsUngrouped => Kind == RepoGroupKind.Ungrouped;

    /// <summary>Repositories can be dragged into this group (the My groups view).</summary>
    public bool AcceptsDrops => Kind != RepoGroupKind.Folder;

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Raised when the group is opened or closed, so the choice can be saved.</summary>
    public event EventHandler? ExpandedChanged;

    /// <summary>Raised when the user asks to rename the group.</summary>
    public event EventHandler? RenameRequested;

    public string Name { get; }

    public ObservableCollection<RepoRowViewModel> Rows { get; } = [];

    public AsyncCommand ToggleCommand { get; }

    public AsyncCommand RenameCommand { get; }

    public int Count => Rows.Count;

    /// <summary>How many rows the filter lets through (all of them when there is no filter).</summary>
    public int VisibleCount => Rows.Count(r => r.IsVisible);

    /// <summary>The count in the header: the matching rows.</summary>
    public string CountText => VisibleCount.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Set by the main view model while a filter is active. A group with no matching rows is then hidden.</summary>
    public bool FilterActive
    {
        get => _filterActive;
        set
        {
            if (SetField(ref _filterActive, value))
            {
                OnPropertyChanged(nameof(IsShown));
            }
        }
    }

    /// <summary>False when a filter is active and none of the group's rows match it.</summary>
    public bool IsShown => !_filterActive || VisibleCount > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetField(ref _isExpanded, value))
            {
                ExpandedChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    // The counts cover the rows the filter shows, so the header agrees with what is on screen.
    public int BehindCount => Rows.Count(r => r.IsVisible && r.IsBehind);

    public int ChangedCount => Rows.Count(r => r.IsVisible && r.HasChanges);

    public int AheadCount => Rows.Count(r => r.IsVisible && r.IsAhead);

    public int ProblemCount => Rows.Count(r => r.IsVisible && r.IsError);

    /// <summary>For example "2 behind · 1 ahead · 1 with changes". Empty when every repository is in step.</summary>
    public string AttentionText
    {
        get
        {
            var parts = new List<string>();
            if (BehindCount > 0)
            {
                parts.Add($"{BehindCount} behind");
            }

            if (AheadCount > 0)
            {
                parts.Add($"{AheadCount} ahead");
            }

            if (ChangedCount > 0)
            {
                parts.Add($"{ChangedCount} with changes");
            }

            if (ProblemCount > 0)
            {
                parts.Add(ProblemCount == 1 ? "1 problem" : $"{ProblemCount} problems");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasAttention => BehindCount + AheadCount + ChangedCount + ProblemCount > 0;

    /// <summary>Takes one row out of the group. Returns false when it wasn't in it.</summary>
    public bool RemoveRow(RepoRowViewModel row)
    {
        if (!Rows.Remove(row))
        {
            return false;
        }

        row.PropertyChanged -= OnRowChanged;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmpty));
        OnRowChanged(this, new PropertyChangedEventArgs(null));
        return true;
    }

    /// <summary>Stops listening to the rows when the groups are rebuilt.</summary>
    public void Detach()
    {
        foreach (var row in Rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RepoRowViewModel.IsBehind) or nameof(RepoRowViewModel.HasChanges)
            or nameof(RepoRowViewModel.IsAhead) or nameof(RepoRowViewModel.IsError)
            or nameof(RepoRowViewModel.IsVisible) or null)
        {
            OnPropertyChanged(nameof(VisibleCount));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(IsShown));
            OnPropertyChanged(nameof(BehindCount));
            OnPropertyChanged(nameof(AheadCount));
            OnPropertyChanged(nameof(ChangedCount));
            OnPropertyChanged(nameof(ProblemCount));
            OnPropertyChanged(nameof(AttentionText));
            OnPropertyChanged(nameof(HasAttention));
        }
    }
}

/// <summary>Where a group comes from.</summary>
public enum RepoGroupKind
{
    /// <summary>Made from the parent folder in the By folder view.</summary>
    Folder,

    /// <summary>One of your own groups in the My groups view.</summary>
    Custom,

    /// <summary>The repositories that aren't in any of your groups.</summary>
    Ungrouped,
}
