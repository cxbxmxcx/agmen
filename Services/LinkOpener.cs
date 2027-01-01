using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using Agmen.Hosting;

namespace Agmen.Services;

/// <summary>
/// Opens a link from a session: a web address in the browser, a folder in Explorer, and a file in
/// the app Windows opens it with. A relative path is taken from the session's folder. A program or
/// script is never run from a click: Explorer shows it selected instead.
/// </summary>
internal static class LinkOpener
{
    internal enum Action { Browse, OpenFolder, OpenFile, ShowFile, Missing, Refused }

    internal sealed record Target(Action Action, string Location);

    // Files whose default action runs code, on top of the ones PATHEXT lists.
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".ws", ".wsc", ".msi", ".msp", ".mst", ".msc", ".scr", ".pif", ".lnk", ".url", ".hta", ".cpl", ".reg", ".jar",
        ".application", ".appref-ms", ".scf", ".inf", ".sct", ".py", ".pyw", ".pyz", ".sh", ".bash", ".appx", ".appxbundle",
        ".msix", ".msixbundle", ".appinstaller", ".diagcab", ".settingcontent-ms", ".library-ms", ".search-ms", ".theme",
        ".themepack", ".xll", ".gadget", ".chm", ".iso", ".img", ".vhd", ".vhdx", ".ade", ".adp", ".mde", ".mda", ".rdp",
        ".ins", ".isp", ".job", ".lib", ".sys", ".dll", ".ocx", ".drv", ".cer", ".crt", ".der", ".pfx", ".p12",
        ".wsb", ".msu", ".vb", ".ps2", ".psc1", ".pssc", ".cdxml", ".hlp", ".jnlp", ".ahk", ".au3", ".rb", ".pl", ".website",
        ".appcontent-ms", ".searchconnector-ms", ".vsix", ".accda", ".accdb", ".accde", ".accdr", ".mdb", ".mdw", ".ppam",
        ".xla", ".xlam", ".iqy", ".oqy", ".rqy", ".slk",
    };

    private static readonly Regex GitBashDrive = new(@"^/([A-Za-z])/", RegexOptions.CultureInvariant);

    /// <summary>
    /// The link at a column of a terminal's text. A path with spaces looks like several words, so
    /// the longest run of words that names a file or folder on disk wins over the word alone.
    /// </summary>
    internal static TextLink? At(string text, int column, string? folder)
    {
        var link = Links.At(text, column);
        if (link is { IsWeb: true }) return link;
        return Links.WithSpaces(text, column)
            .FirstOrDefault(l => Resolve(l, folder).Action is Action.OpenFile or Action.OpenFolder or Action.ShowFile) ?? link;
    }

    /// <summary>What a link points at, taken from <paramref name="folder"/> when it is relative. Opens nothing.</summary>
    internal static Target Resolve(TextLink link, string? folder)
    {
        if (!link.IsWeb) return ResolvePath(link.Target, folder);
        if (!Uri.TryCreate(link.Target, UriKind.Absolute, out var uri)) return new(Action.Refused, link.Target);
        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) return new(Action.Browse, uri.AbsoluteUri);
        if (uri.IsFile && !uri.IsUnc) return ResolvePath(uri.LocalPath, folder);
        return new(Action.Refused, link.Target);
    }

    private static Target ResolvePath(string path, string? folder)
    {
        try
        {
            path = path.Trim();
            if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
            // /c/Users/..., as Git Bash writes C:\Users\...
            else if (GitBashDrive.Match(path) is { Success: true } drive)
                path = drive.Groups[1].Value.ToUpperInvariant() + @":\" + path[3..];
            // A path that starts at a slash without a drive belongs to the session's folder, as a relative one does.
            else if (path.Length > 1 && path[0] is '/' or '\\' && path[1] is not ('/' or '\\'))
                path = path.TrimStart('/', '\\');
            bool relative = !Path.IsPathFullyQualified(path);
            if (relative && string.IsNullOrEmpty(folder)) return new(Action.Missing, path);
            var full = Path.GetFullPath(relative ? Path.Combine(folder!, path) : path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return new(Action.Refused, full);
            if (Directory.Exists(full)) return new(Action.OpenFolder, full);
            if (File.Exists(full)) return new(IsRunnable(full) ? Action.ShowFile : Action.OpenFile, full);
            return new(Action.Missing, full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException
                                       or UnauthorizedAccessException or SecurityException)
        {
            return new(Action.Missing, path);
        }
    }

    internal static bool IsRunnable(string file)
    {
        var extension = Path.GetExtension(file);
        if (extension.Length == 0) return false;
        if (Runnable.Contains(extension)) return true;
        var listed = Environment.GetEnvironmentVariable("PATHEXT") ?? "";
        return listed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Any(e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Show a file selected in Explorer; null when it did, otherwise why it didn't.</summary>
    internal static string? Show(string path)
    {
        var target = ResolvePath(path, null);
        return target.Action is Action.OpenFile or Action.ShowFile ? Start(target with { Action = Action.ShowFile }) : Start(target);
    }

    /// <summary>Open a link; null when it opened, otherwise why it didn't, to tell the user.</summary>
    internal static string? Open(TextLink link, string? folder) => Start(Resolve(link, folder));

    private static string? Start(Target target)
    {
        try
        {
            switch (target.Action)
            {
                case Action.Browse:
                case Action.OpenFile:
                    using (Process.Start(new ProcessStartInfo(target.Location) { UseShellExecute = true })) { }
                    break;
                case Action.OpenFolder:
                    using (Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target.Location}\"") { UseShellExecute = true })) { }
                    break;
                case Action.ShowFile:
                    using (Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target.Location}\"") { UseShellExecute = true })) { }
                    break;
                case Action.Missing:
                    return $"There's no file or folder at {target.Location}.";
                default:
                    return $"Agmen doesn't open {target.Location} from a click.";
            }
            Log.Write($"link: {target.Action} {target.Location}");
            return null;
        }
        catch (Exception ex)
        {
            Log.Write($"link: couldn't open {target.Location}: {ex.Message}");
            return $"Couldn't open {target.Location}: {ex.Message}";
        }
    }
}
