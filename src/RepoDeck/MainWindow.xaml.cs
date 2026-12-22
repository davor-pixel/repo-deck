using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RepoDeck.Core.ViewModels;

namespace RepoDeck;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private DispatcherTimer? _autoFetchTimer;

    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Starts the background fetch timer and keeps it in step with the settings menu.</summary>
    public void StartAutoFetch(MainViewModel viewModel)
    {
        _autoFetchTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(viewModel.Features.AutoFetchMinutes) };
        _autoFetchTimer.Tick += async (_, _) => await viewModel.AutoFetchTickAsync();
        _autoFetchTimer.Start();

        viewModel.Features.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FeatureToggles.AutoFetchMinutes))
            {
                _autoFetchTimer.Interval = TimeSpan.FromMinutes(viewModel.Features.AutoFetchMinutes);
            }
        };
    }

    // The window has a handle now, so "Same as Windows" can start following Windows.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            ThemeSwitcher.Apply(viewModel.Features.Theme, this);
            viewModel.Features.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(FeatureToggles.Theme))
                {
                    ThemeSwitcher.Apply(viewModel.Features.Theme, this);
                }
            };
        }
    }

    // When you come back from your editor, re-read local status so new changes show up.
    private async void OnActivated(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            await viewModel.RefreshLocalAsync();
        }
    }

    // Keyboard: F5 refreshes, Shift+F5 fetches all, Ctrl+F goes to the filter box, Esc clears the filter.
    // Pull all has no key on purpose: it changes repositories, so it stays a deliberate click.
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.F5 && modifiers == ModifierKeys.None)
        {
            RunCommand(viewModel.RefreshCommand);
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && modifiers == ModifierKeys.Shift)
        {
            RunCommand(viewModel.FetchAllCommand);
            e.Handled = true;
        }
        else if (e.Key == Key.F && modifiers == ModifierKeys.Control)
        {
            FilterBox.Focus();
            FilterBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && modifiers == ModifierKeys.None && viewModel.IsFiltering
            && !IsInsideOpenDropDown(e.OriginalSource as DependencyObject))
        {
            // An open branch list keeps Esc for itself (it closes the list).
            RunCommand(viewModel.ClearFilterCommand);
            e.Handled = true;
        }
    }

    private static void RunCommand(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private static bool IsInsideOpenDropDown(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }

            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.DataContext = DataContext;
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnIntervalClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var minutes) && DataContext is MainViewModel viewModel)
        {
            viewModel.Features.AutoFetchMinutes = minutes;
        }
    }

    private void OnReportProblem(object sender, RoutedEventArgs e) => OpenLink(AppInfo.ReportProblemUrl);

    private void OnOpenProjectPage(object sender, RoutedEventArgs e) => OpenLink(AppInfo.ProjectUrl);

    private void OpenLink(string url)
    {
        try
        {
            Launcher.OpenInBrowser(url);
        }
        catch (InvalidOperationException ex)
        {
            MessageDialog.Show(this, "RepoDeck", $"{ex.Message}\n\n{url}");
        }
    }

    private void OnOpenExplorer(object sender, RoutedEventArgs e) => WithRow(sender, row => Launcher.OpenExplorer(row.Path));

    private void OnOpenTerminal(object sender, RoutedEventArgs e) => WithRow(sender, row => Launcher.OpenTerminal(row.Path));

    private void OnOpenVsCode(object sender, RoutedEventArgs e) => WithRow(sender, row => Launcher.OpenVsCode(row.Path));

    private void OnVsCodeItemLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item)
        {
            item.Visibility = Launcher.HasVsCode ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // The branch list isn't read on every refresh. It is loaded when the dropdown opens.
    private async void OnBranchDropDownOpened(object? sender, EventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepoRowViewModel row })
        {
            try
            {
                await row.LoadBranchesAsync();
            }
            catch (Exception ex)
            {
                MessageDialog.Show(this, "RepoDeck", ex.Message);
            }
        }
    }

    // A closed dropdown that has focus changes its selection on the mouse wheel, arrow keys and typed
    // letters. Here that would switch the branch at once, so a branch is only picked from the open list.

    private void OnBranchMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } box)
        {
            return;
        }

        // Let the wheel scroll the repository list instead.
        e.Handled = true;
        if (VisualTreeHelper.GetParent(box) is UIElement parent)
        {
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = box });
        }
    }

    private void OnBranchKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: false } box
            && e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End)
        {
            box.IsDropDownOpen = true;
            e.Handled = true;
        }
    }

    private void OnBranchTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: false })
        {
            e.Handled = true;
        }
    }

    private void WithRow(object sender, Action<RepoRowViewModel> action)
    {
        if (sender is FrameworkElement { DataContext: RepoRowViewModel row })
        {
            try
            {
                action(row);
            }
            catch (InvalidOperationException ex)
            {
                MessageDialog.Show(this, "RepoDeck", ex.Message);
            }
        }
    }
}
