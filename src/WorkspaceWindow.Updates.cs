using System.Windows;

namespace Agmen;

/// <summary>The sidebar's update button, shown once a newer Agmen is downloaded and verified.</summary>
public partial class WorkspaceWindow
{
    /// <summary>The user chose to update and restart; the app confirms and does it.</summary>
    public event Action? UpdateRequested;

    /// <summary>Show the update button for a version ready to install, or hide it with null.</summary>
    public void SetUpdateReady(string? version)
    {
        UpdateButton.Visibility = version is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.Content = version is null ? "" : $"↑  Update to Agmen {version} and restart";
    }

    private void OnUpdateClick(object sender, RoutedEventArgs e) => UpdateRequested?.Invoke();
}
