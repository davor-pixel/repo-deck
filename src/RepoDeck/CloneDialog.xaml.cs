using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RepoDeck.Core.Git;
using RepoDeck.Core.GitHub;

namespace RepoDeck;

public partial class CloneDialog : Wpf.Ui.Controls.FluentWindow
{
    private readonly string _cloneFolder;
    private readonly Func<bool, CancellationToken, Task<GitHubListResult>> _loadGitHubRepos;
    private readonly CancellationTokenSource _closing = new();
    private IReadOnlyList<GitHubRepo> _gitHubRepos = [];
    private bool _folderEditedByUser;
    private bool _settingFolder;

    public CloneDialog(string cloneFolder, Func<bool, CancellationToken, Task<GitHubListResult>> loadGitHubRepos)
    {
        InitializeComponent();
        _cloneFolder = cloneFolder;
        _loadGitHubRepos = loadGitHubRepos;
        UpdateState();
    }

    public string Url => UrlInput.Text.Trim();
    public string FolderName => FolderInput.Text.Trim();

    private async void OnLoaded(object sender, RoutedEventArgs e) => await LoadAsync(forceReload: false);

    private async void OnReload(object sender, RoutedEventArgs e) => await LoadAsync(forceReload: true);

    private async Task LoadAsync(bool forceReload)
    {
        GitHubNote.Text = "Loading your GitHub repositories…";
        ReloadButton.IsEnabled = false;
        try
        {
            var result = await _loadGitHubRepos(forceReload, _closing.Token);
            // A failed reload comes back with the old list and the problem: keep the list on screen.
            _gitHubRepos = result.Repositories;
            GitHubNote.Text = result.Problem
                ?? (_gitHubRepos.Count == 0
                    ? "No repositories found for your GitHub account. You can still paste an address below."
                    : "Pick one to fill in the address below, or paste any other address.");
            LoadedText.Text = result.LoadedAt is { } at ? $"Loaded {at.ToLocalTime():HH:mm}" : string.Empty;
            ApplyFilter();
            ReloadButton.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            // The window was closed while loading.
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e) => _closing.Cancel();

    private void OnFilterChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var filter = FilterInput.Text.Trim();
        GitHubList.ItemsSource = filter.Length == 0
            ? _gitHubRepos
            : _gitHubRepos.Where(r => r.NameWithOwner.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                   || (r.Description?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
    }

    private void OnGitHubPicked(object sender, SelectionChangedEventArgs e)
    {
        if (GitHubList.SelectedItem is GitHubRepo repo)
        {
            // A new pick suggests its own folder name again.
            _folderEditedByUser = false;
            UrlInput.Text = repo.Url;
        }
    }

    private void OnGitHubDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GitHubList.SelectedItem is GitHubRepo && OkButton.IsEnabled)
        {
            DialogResult = true;
        }
    }

    private void OnUrlChanged(object sender, TextChangedEventArgs e)
    {
        // Keep suggesting the folder name from the address until the user types their own.
        if (!_folderEditedByUser)
        {
            _settingFolder = true;
            FolderInput.Text = CloneTarget.FolderNameFromUrl(UrlInput.Text);
            _settingFolder = false;
        }

        UpdateState();
    }

    private void OnFolderChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingFolder)
        {
            _folderEditedByUser = FolderInput.Text.Length > 0;
        }

        UpdateState();
    }

    private void UpdateState()
    {
        var validName = CloneTarget.IsValidFolderName(FolderName);
        var target = validName ? Path.Combine(_cloneFolder, FolderName) : null;
        var exists = target is not null && (Directory.Exists(target) || File.Exists(target));

        TargetText.Text = target is null
            ? $"Clones into a new folder in {_cloneFolder}"
            : exists ? $"{target} already exists. Pick another folder name." : $"Clones into {target}";
        TargetText.SetResourceReference(TextBlock.ForegroundProperty,
            exists ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
        OkButton.IsEnabled = Url.Length > 0 && validName && !exists;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
