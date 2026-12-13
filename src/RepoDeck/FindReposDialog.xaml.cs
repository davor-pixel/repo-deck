using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using RepoDeck.Core.ViewModels;

namespace RepoDeck;

public partial class FindReposDialog : Wpf.Ui.Controls.FluentWindow
{
    private readonly FindReposViewModel _search;

    public FindReposDialog(FindReposViewModel search)
    {
        InitializeComponent();
        _search = search;
        DataContext = search;
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Folder to search" };
        if (dialog.ShowDialog(this) == true)
        {
            _search.AddRoot(dialog.FolderName);
        }
    }

    private void OnAdd(object sender, RoutedEventArgs e) => DialogResult = true;

    // Closing the window stops a search that is still running.
    private void OnClosing(object? sender, CancelEventArgs e) => _search.Stop();
}
