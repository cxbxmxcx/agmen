using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Agmen.Hosting;
using Agmen.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace Agmen;

/// <summary>
/// Text whose web addresses and file paths can be clicked, for a TextBlock in place of its Text:
/// <c>local:LinkText.Text="{Binding Note}" local:LinkText.Folder="{Binding Cwd}"</c>. A relative
/// path is taken from the folder, the session's own.
/// </summary>
public static class LinkText
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(LinkText), new PropertyMetadata(null, (d, _) => Render(d)));

    /// <summary>The folder a relative path is taken from. Where the text names it, that is a link too.</summary>
    public static readonly DependencyProperty FolderProperty = DependencyProperty.RegisterAttached(
        "Folder", typeof(string), typeof(LinkText), new PropertyMetadata(null, (d, _) => Render(d)));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);
    public static string? GetFolder(DependencyObject d) => (string?)d.GetValue(FolderProperty);
    public static void SetFolder(DependencyObject d, string? value) => d.SetValue(FolderProperty, value);

    /// <summary>Where a link that couldn't be opened is reported: the workspace's footer.</summary>
    internal static Action<string>? Report { get; set; }

    internal static readonly Brush LinkBrush = Frozen(0x8A, 0xB4, 0xF8);

    private static void Render(DependencyObject d)
    {
        if (d is not TextBlock block) return;
        var text = GetText(block) ?? "";
        block.Inlines.Clear();
        int at = 0;
        foreach (var link in Links.Find(text, GetFolder(block)))
        {
            if (link.Start > at) block.Inlines.Add(new Run(text[at..link.Start]));
            var hyperlink = new Hyperlink(new Run(text.Substring(link.Start, link.Length)))
            {
                Foreground = LinkBrush,
                ToolTip = link.IsWeb ? $"Open {link.Target}" : $"Open {Path.GetFileName(link.Target.TrimEnd('/', '\\'))}",
            };
            hyperlink.Click += (_, e) =>
            {
                e.Handled = true;
                if (LinkOpener.Open(link, GetFolder(block)) is { } problem) Report?.Invoke(problem);
            };
            block.Inlines.Add(hyperlink);
            at = link.Start + link.Length;
        }
        if (at < text.Length) block.Inlines.Add(new Run(text[at..]));
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
