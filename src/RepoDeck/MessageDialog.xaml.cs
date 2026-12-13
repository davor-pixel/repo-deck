using System.Windows;
using Wpf.Ui.Controls;

namespace RepoDeck;

/// <summary>A message or a yes/no question in RepoDeck's own look, light or dark.</summary>
public partial class MessageDialog : FluentWindow
{
    private MessageDialog(Window? owner, string title, string message)
    {
        InitializeComponent();
        Title = title;
        Bar.Title = title;
        Body.Text = message;
        if (owner is { IsLoaded: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    /// <summary>Shows a message with an OK button.</summary>
    public static void Show(Window? owner, string title, string message)
    {
        var dialog = new MessageDialog(owner, title, message);
        dialog.Glyph.Symbol = SymbolRegular.Warning24;
        dialog.Glyph.SetResourceReference(ForegroundProperty, "SystemFillColorCautionBrush");
        dialog.ShowDialog();
    }

    /// <summary>
    /// Asks a question. Returns true only when the user presses <paramref name="confirmText"/>.
    /// <paramref name="details"/> are shown as a highlighted list, for warnings.
    /// </summary>
    public static bool Confirm(Window? owner, string title, string message, IReadOnlyList<string> details,
        string confirmText, bool destructive)
    {
        var dialog = new MessageDialog(owner, title, message);
        dialog.PrimaryButton.Content = confirmText;
        dialog.PrimaryButton.IsDefault = false;
        dialog.SecondaryButton.Visibility = Visibility.Visible;
        dialog.SecondaryButton.IsDefault = true;
        if (destructive)
        {
            dialog.PrimaryButton.Appearance = ControlAppearance.Danger;
            dialog.Glyph.Symbol = SymbolRegular.Delete24;
            dialog.Glyph.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
        }

        if (details.Count > 0)
        {
            dialog.Details.ItemsSource = details;
            dialog.DetailsBox.Visibility = Visibility.Visible;
        }

        return dialog.ShowDialog() == true;
    }

    private void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (SecondaryButton.Visibility == Visibility.Visible)
        {
            DialogResult = true;
        }
        else
        {
            Close();
        }
    }
}
