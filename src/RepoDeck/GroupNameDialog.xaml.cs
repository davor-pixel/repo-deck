using System.Windows;
using Wpf.Ui.Controls;

namespace RepoDeck;

/// <summary>Asks for a group name: one of your groups, a new name, or (when offered) Ungrouped.</summary>
public partial class GroupNameDialog : FluentWindow
{
    public GroupNameDialog(string title, string current, IReadOnlyList<string> existingGroups, bool offerUngrouped)
    {
        InitializeComponent();
        Title = title;
        Bar.Title = title;
        NameInput.ItemsSource = existingGroups;
        NameInput.Text = current;
        if (offerUngrouped)
        {
            UngroupedButton.Visibility = Visibility.Visible;
        }
    }

    /// <summary>The name typed or picked; empty for Ungrouped.</summary>
    public string GroupName { get; private set; } = string.Empty;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = NameInput.Text.Trim();
        if (name.Length == 0)
        {
            NameInput.Focus();
            return;
        }

        GroupName = name;
        DialogResult = true;
    }

    private void OnUngrouped(object sender, RoutedEventArgs e)
    {
        GroupName = string.Empty;
        DialogResult = true;
    }
}
