using System.Text.RegularExpressions;

namespace Agmen.Hosting;

/// <summary>
/// A link in a session's text: a web address, or a file or folder path, absolute or relative to
/// the session's folder. <see cref="Start"/> and <see cref="Length"/> cover the text as shown,
/// with any line number; <see cref="Target"/> is the address or path alone.
/// </summary>
public sealed record TextLink(int Start, int Length, string Target, bool IsWeb, int? Line = null);

/// <summary>
/// Finds web addresses and file paths in text, as agents print them: bare or in a markdown link,
/// as a tool call such as Update(src/app.cs), with a line number such as app.cs:42 or app.cs(42,5),
/// and without the punctuation around them.
/// </summary>
internal static class Links
{
    /// <summary>How many words on each side of a click a path with spaces may reach.</summary>
    private const int MostWords = 6;

    private static readonly Regex Web = new(@"\b(?:https?|file)://[^\s""'`<>]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Words, split at spaces, quotes and the lines agents draw boxes with.
    private static readonly Regex Word = new(@"[^\s""'`<>|│┃║]+", RegexOptions.CultureInvariant);
    private static readonly Regex LineNumber = new(@"(?::(\d{1,7})(?::\d{1,5})?|\((\d{1,7})(?:,\d{1,5})?\))$", RegexOptions.CultureInvariant);
    private static readonly Regex ToolCall = new(@"^[A-Za-z][\w-]*\((.+)\)$", RegexOptions.CultureInvariant);
    private static readonly Regex Drive = new(@"^[A-Za-z]:[\\/]", RegexOptions.CultureInvariant);
    private static readonly Regex Extension = new(@"\.[A-Za-z][A-Za-z0-9]{0,9}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The links in a text, to show as links. A relative path needs a folder separator and a file
    /// extension, or a leading ./ or ../, so ordinary words such as and/or stay plain. Where the
    /// text names <paramref name="folder"/>, all of it is one link, spaces and all.
    /// </summary>
    internal static List<TextLink> Find(string? text, string? folder = null)
    {
        var links = Scan(text ?? "", anyFile: false);
        if (string.IsNullOrEmpty(text) || folder is null || !LooksLikePath(folder, anyFile: true)) return links;
        int at = text.IndexOf(folder, StringComparison.OrdinalIgnoreCase), end = at + folder.Length;
        if (at < 0 || end < text.Length && !char.IsWhiteSpace(text[end])) return links;
        links.RemoveAll(l => l.Start < end && at < l.Start + l.Length);
        links.Add(new TextLink(at, folder.Length, folder, IsWeb: false));
        links.Sort((a, b) => a.Start.CompareTo(b.Start));
        return links;
    }

    /// <summary>
    /// The link at a column, for a click in a terminal. Any word that could name a file counts,
    /// such as README.md or src/components, since the click then checks that it exists.
    /// </summary>
    internal static TextLink? At(string? text, int column) =>
        Scan(text ?? "", anyFile: true).FirstOrDefault(l => column >= l.Start && column < l.Start + l.Length);

    /// <summary>
    /// The paths with spaces that a click at a column could mean, longest first: every run of words
    /// around it, one space apart, that reads as a path. Only a look at the disk tells which is one.
    /// </summary>
    internal static IEnumerable<TextLink> WithSpaces(string text, int column)
    {
        var words = Word.Matches(text);
        int at = -1;
        for (int i = 0; i < words.Count && words[i].Index <= column; i++) at = i;
        if (at < 0) return [];
        bool Joined(int i) => words[i].Index + words[i].Length + 1 == words[i + 1].Index && text[words[i + 1].Index - 1] == ' ';
        int first = at, last = at;
        while (first > 0 && at - first < MostWords && Joined(first - 1)) first--;
        while (last < words.Count - 1 && last - at < MostWords && Joined(last)) last++;
        var found = new List<TextLink>();
        for (int i = first; i <= at; i++)
            for (int j = Math.Max(at, i + 1); j <= last; j++)
                if (PathIn(text, words[i].Index, words[j].Index + words[j].Length, anyFile: true) is { } link
                    && link.Target.Contains(' ') && column >= link.Start && column < link.Start + link.Length)
                    found.Add(link);
        return found.OrderByDescending(l => l.Length);
    }

    private static List<TextLink> Scan(string text, bool anyFile)
    {
        var links = new List<TextLink>();
        foreach (Match m in Web.Matches(text))
        {
            int end = TrimEnd(text, m.Index, m.Index + m.Length);
            if (end > m.Index) links.Add(new TextLink(m.Index, end - m.Index, text[m.Index..end], IsWeb: true));
        }
        foreach (Match m in Word.Matches(text))
        {
            if (links.Any(l => m.Index < l.Start + l.Length && l.Start < m.Index + m.Length)) continue;
            if (PathIn(text, m.Index, m.Index + m.Length, anyFile) is { } link) links.Add(link);
        }
        links.Sort((a, b) => a.Start.CompareTo(b.Start));
        return links;
    }

    private static TextLink? PathIn(string text, int start, int end, bool anyFile)
    {
        // [text](path), as markdown writes a link: the path is what's in the parentheses.
        int markdown = text.LastIndexOf("](", end - 1, end - start, StringComparison.Ordinal);
        if (markdown >= start) start = markdown + 2;
        while (start < end && text[start] is '(' or '[' or '{' or '<') start++;
        end = TrimEnd(text, start, end);
        // Update(src/app.cs), as Claude Code shows a tool call on a file.
        if (ToolCall.Match(text[start..end]) is { Success: true } call)
        {
            start += call.Groups[1].Index;
            end = TrimEnd(text, start, start + call.Groups[1].Length);
        }
        if (end - start < 2) return null;

        var shown = text[start..end];
        int? line = null;
        var path = shown;
        if (LineNumber.Match(shown) is { Success: true } number)
        {
            line = int.Parse(number.Groups[1].Success ? number.Groups[1].Value : number.Groups[2].Value);
            path = shown[..number.Index];
        }
        return LooksLikePath(path, anyFile) ? new TextLink(start, end - start, path, IsWeb: false, line) : null;
    }

    internal static bool LooksLikePath(string path, bool anyFile)
    {
        if (path.Length < 2 || path.Length > 1024 || path.Contains("://", StringComparison.Ordinal)) return false;
        // A network share is never opened from a click: Windows would sign in to it with your account.
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return false;
        if (path.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0 || !path.Any(char.IsLetter)) return false;
        if (Drive.IsMatch(path) || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            return true;
        bool dotted = path.StartsWith("./", StringComparison.Ordinal) || path.StartsWith(@".\", StringComparison.Ordinal)
                      || path.StartsWith("../", StringComparison.Ordinal) || path.StartsWith(@"..\", StringComparison.Ordinal);
        bool separator = path.IndexOfAny(['/', '\\']) >= 0;
        bool extension = Extension.IsMatch(path.TrimEnd('/', '\\'));
        return anyFile ? dotted || separator || extension : dotted || (separator && extension);
    }

    /// <summary>Drop punctuation after a link, and a closing bracket it didn't open.</summary>
    private static int TrimEnd(string text, int start, int end)
    {
        while (end > start)
        {
            char c = text[end - 1];
            if (c is '.' or ',' or ';' or ':' or '!' or '?' or '…') end--;
            else if (c is ')' or ']' or '}' or '>' && Unopened(text, start, end, c)) end--;
            else break;
        }
        return end;
    }

    private static bool Unopened(string text, int start, int end, char close)
    {
        char open = close switch { ')' => '(', ']' => '[', '}' => '{', _ => '<' };
        int depth = 0;
        for (int i = start; i < end; i++)
            if (text[i] == open) depth++;
            else if (text[i] == close) depth--;
        return depth < 0;
    }
}
