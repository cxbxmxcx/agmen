using System.IO;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// Links in session text: web addresses and paths as agents print them, without the punctuation
/// around them; the stricter rule for text shown as links; and what a click opens, relative to the
/// session's folder, never running a program and never reaching for a network share.
/// </summary>
internal static class LinkChecks
{
    internal static void Run()
    {
        // Web addresses: trailing punctuation and an unopened bracket are left out, brackets it opened stay.
        Single("Pull request: https://github.com/cxbxmxcx/agmen/pull/3.", "https://github.com/cxbxmxcx/agmen/pull/3", web: true);
        Single("(see https://example.com/a_(b)?q=1#x)", "https://example.com/a_(b)?q=1#x", web: true);
        Single("[the release](https://github.com/cxbxmxcx/agmen/releases/tag/v0.3.0)", "https://github.com/cxbxmxcx/agmen/releases/tag/v0.3.0", web: true);

        // Paths as agents print them.
        var edited = Links.Find(@"Edited Hosting/HistoryTree.cs:42 and C:\agmen-demo\links\notes.md today");
        Check(edited.Count == 2 && edited[0] is { Target: "Hosting/HistoryTree.cs", Line: 42, IsWeb: false }
              && Shown(@"Edited Hosting/HistoryTree.cs:42 and C:\agmen-demo\links\notes.md today", edited[0]) == "Hosting/HistoryTree.cs:42"
              && edited[1].Target == @"C:\agmen-demo\links\notes.md", "a relative path with a line number and a drive path");
        Single("See [the notes](docs/releases/v0.3.0.md) for more", "docs/releases/v0.3.0.md");
        Single("⏺ Update(Hosting/HistoryTree.cs)", "Hosting/HistoryTree.cs");
        Single(@"  ⎿  Read(C:\work\app\Program.cs)", @"C:\work\app\Program.cs");
        Check(Links.Find("src/App.cs(12,5): error CS0001").Single() is { Target: "src/App.cs", Line: 12 }, "a compiler's file(line,column)");
        Single("notes in ~/notes/today.md, ok", "~/notes/today.md");
        Single("| ./build.ps1 |", "./build.ps1");

        // Shown as links: prose stays plain. A click is looser, since it checks the file exists.
        const string prose = "and/or v0.3.0 on 11/28/2026, e.g. README.md";
        Check(Links.Find(prose).Count == 0, "prose shown as links");
        Check(Links.At(prose, prose.IndexOf("and/or", StringComparison.Ordinal) + 1) is { Target: "and/or" }, "a click on a word with a slash");
        Check(Links.At(prose, prose.IndexOf("README", StringComparison.Ordinal) + 2) is { Target: "README.md" }, "a click on a bare file name");
        Check(Links.At(prose, prose.IndexOf("v0.3.0", StringComparison.Ordinal) + 1) is null, "a version number");
        Check(Links.At(prose, prose.IndexOf("11/28", StringComparison.Ordinal) + 1) is null, "a date");
        Check(Links.At("Edited Hosting/HistoryTree.cs today", 2) is null, "a click beside a link");

        // A session's own folder is one link where the text names it, spaces and all.
        const string spaced = @"C:\My Drive\Course notes";
        Check(Links.Find(spaced + "   ·   closed 2 h ago, see docs/a.md", spaced) is [{ Target: spaced, Start: 0 }, { Target: "docs/a.md" }], "a folder with spaces");
        Check(Links.Find(@"Codex in " + spaced, spaced) is [{ Target: spaced, Start: 9 }], "a folder with spaces at the end of the text");
        Check(Links.Find(spaced + @"\a.md", spaced) is [{ Target: @"C:\My" }, ..], "a longer path isn't the folder");
        Check(Links.Find(@"in \\server\my share", @"\\server\my share").Count == 0, "a folder on a network share");

        // Network shares are never links.
        Check(Links.Find(@"\\server\share\file.txt and //server/share/file.txt").Count == 0
              && Links.At(@"\\server\share\file.txt", 4) is null, "a network share");

        Resolution();
        PathsWithSpaces();
    }

    private static void Resolution()
    {
        string folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDir, "link-checks")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "docs"));
        File.WriteAllText(Path.Combine(folder, "docs", "a.md"), "notes");
        File.WriteAllText(Path.Combine(folder, "tool.exe"), "");
        File.WriteAllText(Path.Combine(folder, "script.ps1"), "");
        var doc = Path.Combine(folder, "docs", "a.md");

        Expect("docs/a.md:3", folder, LinkOpener.Action.OpenFile, doc);
        Expect(@"docs\a.md", folder, LinkOpener.Action.OpenFile, doc);
        Expect("/docs/a.md", folder, LinkOpener.Action.OpenFile, doc);
        Expect("docs", folder, LinkOpener.Action.OpenFolder, Path.Combine(folder, "docs"));
        Expect(doc, null, LinkOpener.Action.OpenFile, doc);
        var gitBash = "/" + char.ToLowerInvariant(doc[0]) + doc[2..].Replace('\\', '/');
        Expect(gitBash, null, LinkOpener.Action.OpenFile, doc);
        Expect("tool.exe", folder, LinkOpener.Action.ShowFile, Path.Combine(folder, "tool.exe"));
        Expect("script.ps1", folder, LinkOpener.Action.ShowFile, Path.Combine(folder, "script.ps1"));
        Expect("missing.md", folder, LinkOpener.Action.Missing, Path.Combine(folder, "missing.md"));
        Expect("docs/a.md", null, LinkOpener.Action.Missing, "docs/a.md");

        Check(LinkOpener.Resolve(new TextLink(0, 0, "https://example.com/x?y=1", IsWeb: true), folder)
              is { Action: LinkOpener.Action.Browse, Location: "https://example.com/x?y=1" }, "a web address");
        Check(LinkOpener.Resolve(new TextLink(0, 0, "javascript:alert(1)", IsWeb: true), folder).Action == LinkOpener.Action.Refused,
            "an address that isn't http or https");
        Check(LinkOpener.Resolve(new TextLink(0, 0, new Uri(doc).AbsoluteUri, IsWeb: true), folder) is { Action: LinkOpener.Action.OpenFile } f
              && f.Location == doc, "a file address");
        Check(LinkOpener.Resolve(new TextLink(0, 0, "file://server/share/x.txt", IsWeb: true), folder).Action == LinkOpener.Action.Refused,
            "a file address on a network share");
        Check(LinkOpener.Resolve(new TextLink(0, 0, @"\\server\share\x.txt", IsWeb: false), folder).Action == LinkOpener.Action.Refused,
            "a network share path");
        Check(LinkOpener.Resolve(new TextLink(0, 0, "~/", IsWeb: false), folder) is { Action: LinkOpener.Action.OpenFolder } home
              && home.Location.TrimEnd('\\') == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\'), "the home folder");
        Check(LinkOpener.IsRunnable("x.PY") && LinkOpener.IsRunnable("y.lnk") && LinkOpener.IsRunnable("box.wsb") && !LinkOpener.IsRunnable("z.md"), "what counts as a program");
    }

    /// <summary>A click in a path with spaces, which only the disk tells apart from the words around it.</summary>
    private static void PathsWithSpaces()
    {
        string folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDir, "link spaces")).FullName;
        var notes = Directory.CreateDirectory(Path.Combine(folder, "My Drive", "Course notes")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "My"));
        var still = Path.Combine(notes, "welcome still.png");
        File.WriteAllText(still, "");
        File.WriteAllText(Path.Combine(folder, "app.cs"), "");

        void Clicks(string before, string path, string after, string expected)
        {
            var text = before + path + after;
            for (int i = 0; i < path.Length; i++)
            {
                if (path[i] == ' ') continue;
                var link = LinkOpener.At(text, before.Length + i, folder);
                var target = link is null ? null : LinkOpener.Resolve(link, folder);
                if (target?.Location != expected) throw new Exception($"A click at '{path[i..]}' in '{text}': got {target}.");
            }
        }
        Clicks("> [image] ", still, " (2 KB)", still);
        Clicks("Saved it to ", still, ".", still);
        Clicks("Read(", still, ")", still);
        Clicks("see ", "My Drive/Course notes/welcome still.png", ":12 for it", still);
        Clicks("in ", Path.Combine(folder, "My Drive"), " today", Path.Combine(folder, "My Drive"));
        Clicks("Edited ", "app.cs", " and the rest of it", Path.Combine(folder, "app.cs"));
        Check(LinkOpener.At("Edited app.cs and the rest", 15, folder) is null, "a word beside a link");
        Check(LinkOpener.At("open https://example.com/a now", 10, folder) is { IsWeb: true, Target: "https://example.com/a" }, "a web address among words");
        Check(LinkOpener.At(@"C:\no such\file here.png", 1, folder) is { Target: @"C:\no" }, "a path that isn't there");
        Check(!Links.WithSpaces(@"\\server\my share\a b.png", 4).Any(), "a network share with spaces");
    }

    private static void Expect(string path, string? folder, LinkOpener.Action action, string location)
    {
        var link = Links.At(path, 1) ?? new TextLink(0, path.Length, path, IsWeb: false);
        var target = LinkOpener.Resolve(link, folder);
        if (target.Action != action || !string.Equals(target.Location.TrimEnd('\\'), location.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new Exception($"Link '{path}' from '{folder}': expected {action} {location}, got {target.Action} {target.Location}.");
    }

    private static void Single(string text, string target, bool web = false)
    {
        var found = Links.Find(text);
        if (found.Count != 1 || found[0].Target != target || found[0].IsWeb != web)
            throw new Exception($"In '{text}': expected the link '{target}', found {string.Join(", ", found.Select(l => $"'{l.Target}'"))}.");
        if (Links.At(text, found[0].Start + found[0].Length - 1)?.Target != target)
            throw new Exception($"In '{text}': a click on the last character of '{target}' missed it.");
    }

    private static string Shown(string text, TextLink link) => text.Substring(link.Start, link.Length);

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Link check failed: {what}.");
    }
}
