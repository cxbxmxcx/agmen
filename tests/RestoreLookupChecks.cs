using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// Finding a Claude Code session when two project folders hold a copy of its transcript.
/// Renaming a project folder makes Claude Code copy its transcripts under the new folder's
/// slug, and the old slug folder can keep a stale copy whose folder no longer exists.
/// </summary>
internal static class RestoreLookupChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("agmen-restore-");
        try
        {
            var projects = Directory.CreateDirectory(Path.Combine(root.FullName, "projects")).FullName;
            string Folder(string name, bool exists)
            {
                var path = Path.Combine(root.FullName, name);
                if (exists) Directory.CreateDirectory(path);
                return path;
            }
            string Copy(string sessionId, string cwd, DateTime written)
            {
                var dir = Directory.CreateDirectory(Path.Combine(projects, Regex.Replace(cwd, "[^A-Za-z0-9]", "-"))).FullName;
                var file = Path.Combine(dir, sessionId + ".jsonl");
                File.WriteAllText(file,
                    $"{{\"type\":\"user\",\"cwd\":{JsonSerializer.Serialize(cwd)},\"entrypoint\":\"cli\",\"sessionId\":\"{sessionId}\",\"message\":{{\"content\":\"hi\"}}}}\n");
                File.SetLastWriteTime(file, written);
                return file;
            }

            // A project renamed from a-renamed-away to b-renamed-to. The stale copy is listed
            // first and is even the newer one, so neither folder order nor age alone finds the
            // live copy: only trying every copy does.
            var renamed = Guid.NewGuid().ToString();
            var gone = Folder("a-renamed-away", exists: false);
            var live = Folder("b-renamed-to", exists: true);
            var staleCopy = Copy(renamed, gone, DateTime.Now.AddHours(-1));
            var liveCopy = Copy(renamed, live, DateTime.Now.AddHours(-2));
            Check(Path.GetFileName(Directory.EnumerateDirectories(projects).First()) == Path.GetFileName(Path.GetDirectoryName(staleCopy)),
                "the stale copy's folder is listed first");

            Check(RestoreService.FindSession(projects, renamed)?.Cwd == live,
                "a stale copy in a vanished folder doesn't hide the live one");
            Check(RestoreService.FindTranscriptPath(projects, renamed, cwd: null) == liveCopy,
                "the transcript path skips a copy whose folder vanished");
            Check(RestoreService.FindTranscriptPath(projects, renamed, cwd: live) == liveCopy,
                "the transcript path under the session's own folder comes first");

            // Two copies whose folders both exist: the most recently written one wins.
            var twice = Guid.NewGuid().ToString();
            var older = Folder("c-older", exists: true);
            var newer = Folder("d-newer", exists: true);
            Copy(twice, older, DateTime.Now.AddHours(-3));
            var newerCopy = Copy(twice, newer, DateTime.Now.AddMinutes(-5));

            Check(RestoreService.FindSession(projects, twice)?.Cwd == newer, "the newer of two valid copies wins");
            Check(RestoreService.FindTranscriptPath(projects, twice, cwd: null) == newerCopy,
                "the transcript path takes the newer of two valid copies");

            var recent = RestoreService.RecentFromTranscripts(projects, TimeSpan.FromDays(1));
            Check(recent.Count(r => r.Entry.SessionId == twice) == 1 && recent.Single(r => r.Entry.SessionId == twice).Entry.Cwd == newer,
                "recent sessions list a session with two valid copies once, under the newer copy's folder");
            Check(recent.Count(r => r.Entry.SessionId == renamed) == 1 && recent.Single(r => r.Entry.SessionId == renamed).Entry.Cwd == live,
                "recent sessions list a renamed project's session under its new folder");

            Check(RestoreService.FindSession(projects, Guid.NewGuid().ToString()) is null, "an unknown id finds nothing");

            // A session goes by the last name its user gave it, else the last title Claude wrote, else its folder.
            string NameAfter(params string[] records)
            {
                var id = Guid.NewGuid().ToString();
                File.AppendAllText(Copy(id, older, DateTime.Now), string.Concat(records.Select(r => r + "\n")));
                return RestoreService.FindSession(projects, id)!.Name;
            }
            const string first = """{"type":"ai-title","aiTitle":"Fix the cache","sessionId":"x"}""", later = """{"type":"ai-title","aiTitle":"Fix the cache and its tests","sessionId":"x"}""",
                given = """{"type":"custom-title","customTitle":"cache-fix","sessionId":"x"}""", talk = """{"type":"user","message":{"content":"{\"type\":\"custom-title\",\"customTitle\":\"not me\"}"}}""";
            Check(NameAfter(first, later) == "Fix the cache and its tests", "a session goes by the last title Claude wrote");
            Check(NameAfter(first, given, later, talk) == "cache-fix", "the name its user gave it comes first, and a message about titles isn't one");
            Check(NameAfter() == "c-older", "a session without a title goes by its folder");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Restore lookup check failed: {what}.");
    }
}
