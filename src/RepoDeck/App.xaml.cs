using System.Windows;
using System.Windows.Threading;
using RepoDeck.Core.Git;
using RepoDeck.Core.GitHub;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;

namespace RepoDeck;

public partial class App : Application
{
    private SingleInstance? _singleInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        _singleInstance = SingleInstance.TryStart(() => Dispatcher.BeginInvoke(() => SingleInstance.Activate(MainWindow)), out var outOfReach);
        if (_singleInstance is null)
        {
            // RepoDeck is already running; it has been asked to come to the front, when Windows allows that.
            if (outOfReach)
            {
                MessageDialog.Show(null, "RepoDeck", "RepoDeck is already running, but as administrator or as another user, "
                    + "so its window can't be brought to the front from here. Switch to it from the taskbar, or close it and start RepoDeck again.");
            }

            Shutdown();
            return;
        }

        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var settingsPath = AppSettings.DefaultPath;
        var loaded = AppSettings.LoadWithReport(settingsPath);
        var settings = loaded.Settings;
        var git = new GitService(new GitRunner());
        ThemeSwitcher.Apply(settings.Theme);

        var window = new MainWindow();
        var viewModel = new MainViewModel(git, new WpfPrompts(window), settings, settingsPath,
            new ShellRecycler(window), GitHubCli.CreateDefault());
        window.DataContext = viewModel;
        MainWindow = window;
        window.RestorePlacement(settings);
        window.Show();

        var initializing = viewModel.InitializeAsync();
        if (loaded.Problem is not null)
        {
            MessageDialog.Show(window, "RepoDeck", loaded.Problem);
        }

        await initializing;
        window.StartAutoFetch(viewModel);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageDialog.Show(Current?.MainWindow, "RepoDeck", e.Exception.Message);
        e.Handled = true;
    }
}
