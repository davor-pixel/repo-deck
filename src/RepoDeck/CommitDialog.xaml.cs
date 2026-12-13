using System.Windows;
using System.Windows.Controls;
using RepoDeck.Core.Git;

namespace RepoDeck;

public partial class CommitDialog : Wpf.Ui.Controls.FluentWindow
{
    private const int MaxListed = 200;

    private sealed record Line(string Label, string Text);

    public CommitDialog(string repoName, int changedFiles, IReadOnlyList<ChangedFile>? changes)
    {
        InitializeComponent();
        // A new folder counts as one change, however many files are in it.
        Heading.Text = $"Commit all {changedFiles} {(changedFiles == 1 ? "change" : "changes")} in {repoName}. Message:";
        if (changes is null)
        {
            ListNote.Text = "The list of changes couldn't be read. Commit still includes all of them.";
            ListFrame.Visibility = Visibility.Collapsed;
            return;
        }

        ListNote.Visibility = Visibility.Collapsed;
        var lines = changes.Take(MaxListed).Select(c => new Line(c.Label, c.DisplayPath)).ToList();
        if (changes.Count > MaxListed)
        {
            lines.Add(new Line(string.Empty, $"…and {changes.Count - MaxListed} more"));
        }

        ChangeList.ItemsSource = lines;
    }

    public string CommitMessage => MessageInput.Text.Trim();

    private void OnTextChanged(object sender, TextChangedEventArgs e) =>
        OkButton.IsEnabled = !string.IsNullOrWhiteSpace(MessageInput.Text);

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
