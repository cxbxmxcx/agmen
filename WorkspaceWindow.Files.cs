using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Agmen.Hosting;
using Agmen.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using ContextMenu = System.Windows.Controls.ContextMenu;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;

namespace Agmen;

/// <summary>
/// The strip of files above the terminal: the files the selected session sent to the user, newest
/// first, each with a small picture, its caption and its size. A click opens the file. Hiding the
/// strip lasts until the session sends another file; the Files button in the header brings it back.
/// </summary>
public partial class WorkspaceWindow
{
    private const int PictureWidth = 80, PictureHeight = 50;

    private string? _filesSignature;

    private void UpdateFiles(HostedTab? tab)
    {
        var files = tab?.SentFiles ?? [];
        FilesButton.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool shown = files.Count > 0 && !tab!.FilesHidden;
        FilesStrip.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (files.Count > 0)
        {
            FilesButton.Content = $"Files {files.Count}  {(shown ? "▴" : "▾")}";
            FilesButton.ToolTip = shown ? "Hide the files this session sent you" : "Show the files this session sent you";
        }
        if (!shown)
        {
            _filesSignature = null;
            FilesList.Children.Clear();
            return;
        }

        // Rebuilt only when the files change, so a click or a scroll isn't lost to the next poll.
        var signature = tab!.Id + "|" + string.Join("|", files.Select(f => $"{f.Path}*{f.SentAt:O}"));
        if (signature == _filesSignature) return;
        _filesSignature = signature;
        FilesList.Children.Clear();
        foreach (var file in files.Reverse()) FilesList.Children.Add(FileCard(file));
        FilesScroll.ScrollToLeftEnd();
    }

    private Button FileCard(SentFile file)
    {
        var picture = new Border
        {
            Width = PictureWidth, Height = PictureHeight, CornerRadius = new CornerRadius(4), Background = (Brush)FindResource("CardBgHover"),
            Child = new TextBlock
            {
                Text = Path.GetExtension(file.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 5 } kind ? kind : "FILE",
                FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextSecondary"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        TextBlock Line(string text, double size, string brush) => new()
        {
            Text = text, FontSize = size, Foreground = (Brush)FindResource(brush), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var name = Line(file.Name, 12, "TextPrimary");
        name.FontWeight = FontWeights.SemiBold;
        var facts = Line(FileFacts(file), 10.5, "TextSecondary");
        facts.Margin = new Thickness(0, 2, 0, 0);
        var text = new StackPanel { Width = 170, Margin = new Thickness(9, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        if (file.Caption.Length > 0) text.Children.Add(Line(Preview(file.Caption), 11, "TextSecondary"));
        text.Children.Add(facts);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(picture);
        content.Children.Add(text);

        var card = new Button
        {
            Style = (Style)FindResource("ToolButton"), Background = (Brush)FindResource("CardBg"), Padding = new Thickness(5),
            Margin = new Thickness(0, 0, 8, 0), Content = content,
            ToolTip = (file.Caption.Length > 0 ? file.Caption + "\n\n" : "") + file.Path + "\n\nClick to open it. Right-click for more.",
        };
        AutomationProperties.SetName(card, file.Name);
        card.Click += (_, _) => _ = OpenFileAsync(file.Path);
        var menu = new ContextMenu();
        void Item(string header, Action click)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        Item("Open", () => _ = OpenFileAsync(file.Path));
        Item("Show in Explorer", () => _ = OpenFileAsync(file.Path, show: true));
        Item("Copy path", () =>
        {
            try { Clipboard.SetText(file.Path); Notice("Copied the file's path."); }
            catch (Exception) { Notice("The clipboard is in use. Try again."); }
        });
        card.ContextMenu = menu;
        _ = ShowPreviewAsync(file, card, picture, facts);
        return card;
    }

    private async Task ShowPreviewAsync(SentFile file, Button card, Border picture, TextBlock facts)
    {
        double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var preview = await Task.Run(() => FilePreview.Load(file.Path, (int)(PictureWidth * scale), (int)(PictureHeight * scale)));
        if (!preview.Exists)
        {
            card.Opacity = 0.5;
            facts.Text = "no longer there";
        }
        else if (preview.Picture is { } image)
        {
            picture.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            picture.Child = null;
        }
    }

    /// <summary>Open a sent file as a link to it opens, or show it in Explorer.</summary>
    private async Task OpenFileAsync(string path, bool show = false)
    {
        var problem = await Task.Run(() => show ? LinkOpener.Show(path) : LinkOpener.Open(new TextLink(0, path.Length, path, IsWeb: false), null));
        if (problem is not null) Notice(problem);
        FocusSelectedTerminalSoon();
    }

    private static string FileFacts(SentFile file)
    {
        var size = file.Size switch
        {
            < 0 => "",
            < 1024 => $"{file.Size} bytes",
            < 1024 * 1024 => $"{file.Size / 1024.0:0} KB",
            < 1024L * 1024 * 1024 => $"{file.Size / (1024.0 * 1024):0.0} MB",
            _ => $"{file.Size / (1024.0 * 1024 * 1024):0.0} GB",
        };
        var sent = file.SentAt?.LocalDateTime is not { } at ? "" : at.Date == DateTime.Today ? at.ToString("HH:mm") : at.ToString("MMM d, HH:mm");
        return string.Join(" · ", new[] { size, sent }.Where(s => s.Length > 0));
    }

    private void OnFilesClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTab is not { } tab) return;
        tab.HideFiles(!tab.FilesHidden);
        UpdateChrome();
        RequestSave();
        FocusSelectedTerminalSoon();
    }

    /// <summary>The wheel scrolls the strip sideways: it has nothing above or below.</summary>
    private void OnFilesWheel(object sender, MouseWheelEventArgs e)
    {
        FilesScroll.ScrollToHorizontalOffset(FilesScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }
}
