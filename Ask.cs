using System.Windows;
using System.Windows.Controls;
using Agmen.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace Agmen;

/// <summary>
/// A question, or something to tell the user, in the workspace's own look: Windows draws its
/// message box light whatever the windows around it. A blank line parts the question from what it means.
/// </summary>
internal sealed class Ask : Window
{
    private Ask(Window? owner, string text, string caption, string yes, string? no)
    {
        Title = caption;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Background = Res("PanelBg");
        DarkFrame.Apply(this);
        if (owner is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
        }

        var page = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        foreach (var part in text.Split("\n\n"))
        {
            bool first = page.Children.Count == 0;
            page.Children.Add(new TextBlock
            {
                Text = part,
                TextWrapping = TextWrapping.Wrap,
                FontSize = first ? 13.5 : 12.5,
                Foreground = Res(first ? "TextPrimary" : "TextSecondary"),
                Margin = new Thickness(0, first ? 0 : 8, 0, 0),
            });
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var ok = new Button { Content = yes, MinWidth = 76, IsDefault = true, IsCancel = no is null, Style = (Style)FindResource("ToolButton"), Background = Res("AccentDark") };
        ok.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(ok);
        if (no is not null) buttons.Children.Add(new Button { Content = no, MinWidth = 76, IsCancel = true, Style = (Style)FindResource("ToolButton"), Margin = new Thickness(8, 0, 0, 0) });
        page.Children.Add(buttons);
        Content = page;
    }

    /// <summary>Ask whether to go ahead, with what that does on the button. Closing the window means no.</summary>
    internal static bool Confirm(Window? owner, string text, string caption, string yes, string no = "Cancel") =>
        new Ask(owner, text, caption, yes, no).ShowDialog() == true;

    internal static void Tell(Window? owner, string text, string caption) => new Ask(owner, text, caption, "OK", null).ShowDialog();

    private Brush Res(string key) => (Brush)FindResource(key);
}
