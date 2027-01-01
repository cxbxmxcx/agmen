using System.Windows;
using System.Windows.Media;
using Agmen.Agents;
using Agmen.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;
using State = Agmen.Agents.AgentConnect.State;

namespace Agmen;

/// <summary>
/// Where the user connects Antigravity to Agmen, after seeing exactly what that writes to its
/// global config, and disconnects it again. Claude Code and Codex need no connecting.
/// </summary>
public partial class ConnectWindow : Window
{
    private static readonly Brush Green = Frozen(0x3D, 0xDC, 0x84);
    private static readonly Brush Amber = Frozen(0xE5, 0xA5, 0x0A);
    private static readonly Brush Gray = Frozen(0x8E, 0x8E, 0xA8);

    /// <param name="reason">Why the window opened by itself, shown above everything else; null when the user opened it.</param>
    public ConnectWindow(string? reason = null)
    {
        InitializeComponent();
        DarkFrame.Apply(this);
        if (reason is not null)
        {
            Reason.Text = reason;
            Reason.Visibility = Visibility.Visible;
        }
        ShowState();
    }

    private void ShowState()
    {
        var state = AgentConnect.Current;
        StateText.Text = AgentConnect.Describe(state);
        StateText.Foreground = state switch { State.Connected => Green, State.NotInstalled => Gray, _ => Amber };
        ConnectButton.Content = state == State.ConnectedElsewhere ? "Connect here" : "Connect";
        ConnectButton.IsEnabled = state is State.NotConnected or State.ConnectedElsewhere or State.Incomplete;
        DisconnectButton.IsEnabled = state is State.Connected or State.ConnectedElsewhere or State.RegistrationRemaining or State.Incomplete;
        Preview.Text = AgentConnect.Preview();

        var kimi = KimiCleanup.Left();
        KimiText.Text = kimi;
        KimiCard.Visibility = kimi is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnConnect(object sender, RoutedEventArgs e) => Change("Antigravity", AgentConnect.Connect);
    private void OnDisconnect(object sender, RoutedEventArgs e) => Change("Antigravity", AgentConnect.Disconnect);
    private void OnRemoveKimi(object sender, RoutedEventArgs e) => Change("Kimi Code", KimiCleanup.Remove);
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void Change(string agent, Action change)
    {
        try { change(); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Agmen couldn't change {agent}'s config, so it left the file as it was.\n\n{ex.Message}",
                "Connect agents", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        ShowState();
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
