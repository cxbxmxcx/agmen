using System.IO;
using System.Text.Json;
using Agmen.Models;

namespace Agmen.Services;

/// <summary>
/// Remembers Claude Code sessions so they can be reopened as workspace tabs:
/// a continuously updated "last known alive" list for reboot recovery, a
/// deliberately saved session set, and discovery straight from Claude Code's
/// own transcripts for when Agmen was not running before a crash.
/// Launching itself is the workspace's job.
/// </summary>
public static class RestoreService
{
    public sealed record Entry(string SessionId, string Cwd, string Name);
    public sealed record SavedSet(DateTimeOffset SavedAt, List<Entry> Entries);
    public sealed record RecentSession(Entry Entry, DateTime LastActive);

    private static string RestorePath => AppPaths.PathOf("restore.json");
    private static string SetPath => AppPaths.PathOf("saved-set.json");
    private static string ProjectsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    private static string? _lastWritten;

    // ------------------------------------------------------ reboot recovery

    public static List<Entry> LoadPending() => SafeFile.Load<List<Entry>>(RestorePath) ?? new();

    /// <summary>
    /// Persist the current live CLI session set (only when it changed).
    /// Pending not-yet-restored entries are kept so they survive an Agmen
    /// restart that happens before the user clicks Restore.
    /// </summary>
    public static void SaveCurrent(IEnumerable<SessionInfo> live, IEnumerable<Entry> pending)
    {
        try
        {
            var entries = live
                .Where(s => s.Entrypoint == "cli" && !string.IsNullOrEmpty(s.SessionId))
                .Select(s => new Entry(s.SessionId, s.Cwd, s.Name))
                .Concat(pending)
                .DistinctBy(e => e.SessionId)
                .OrderBy(e => e.SessionId)
                .ToList();
            var json = JsonSerializer.Serialize(entries);
            if (json == _lastWritten) return;
            SafeFile.Write(RestorePath, json);
            _lastWritten = json;
        }
        catch (Exception) { /* best-effort */ }
    }

    // ------------------------------------------ recovery from transcripts

    /// <summary>
    /// CLI sessions whose transcript was written within <paramref name="window"/>.
    /// Claude Code writes transcripts itself, so this works even when
    /// Agmen wasn't running before a crash.
    /// </summary>
    public static List<RecentSession> RecentFromTranscripts(TimeSpan window, Func<string, bool>? include = null) =>
        RecentFromTranscripts(ProjectsDir, window, include);

    /// <summary>
    /// A session listed once even when two project folders hold a copy of its transcript (see
    /// <see cref="TranscriptCopies"/>): the most recently written usable copy wins.
    /// </summary>
    internal static List<RecentSession> RecentFromTranscripts(string projectsDir, TimeSpan window, Func<string, bool>? include = null)
    {
        var cutoff = DateTime.Now - window;
        var result = new List<RecentSession>();
        if (!Directory.Exists(projectsDir)) return result;

        foreach (var dir in Directory.EnumerateDirectories(projectsDir))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.jsonl"); } // top level only: subagent transcripts live in subfolders
            catch (Exception) { continue; }

            foreach (var file in files)
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.LastWriteTime < cutoff || include?.Invoke(Path.GetFileNameWithoutExtension(file)) == false) continue;
                    var entry = EntryFromTranscript(file);
                    if (entry is not null) result.Add(new RecentSession(entry, fi.LastWriteTime));
                }
                catch (Exception) { /* unreadable transcript — skip */ }
            }
        }
        return result.OrderByDescending(r => r.LastActive).DistinctBy(r => r.Entry.SessionId).ToList();
    }

    /// <summary>
    /// Every saved copy of a session's transcript, most recently written first. Renaming a
    /// project folder makes Claude Code copy its transcripts to the new folder's slug, and the
    /// old slug folder can keep a stale copy of the same file, whose folder no longer exists.
    /// </summary>
    private static List<FileInfo> TranscriptCopies(string projectsDir, string sessionId)
    {
        var copies = new List<FileInfo>();
        if (!Guid.TryParse(sessionId, out _) || !Directory.Exists(projectsDir)) return copies;
        foreach (var dir in Directory.EnumerateDirectories(projectsDir))
        {
            var file = new FileInfo(Path.Combine(dir, sessionId + ".jsonl"));
            if (file.Exists) copies.Add(file);
        }
        return copies.OrderByDescending(f => f.LastWriteTimeUtc).ToList();
    }

    /// <summary>
    /// True when Claude Code has saved a conversation for this session. A brand-new session
    /// writes nothing until its first message, so it cannot be resumed with --resume.
    /// Any copy will do here; which one to use is <see cref="FindSession(string)"/>'s question.
    /// </summary>
    public static bool HasTranscript(string sessionId)
    {
        if (!Guid.TryParse(sessionId, out _) || !Directory.Exists(ProjectsDir)) return false;
        foreach (var dir in Directory.EnumerateDirectories(ProjectsDir))
            if (File.Exists(Path.Combine(dir, sessionId + ".jsonl"))) return true;
        return false;
    }

    /// <summary>
    /// The transcript file of a session, looking first where its folder says it should be.
    /// Elsewhere, the most recently written copy whose recorded folder still exists, so a stale
    /// copy left behind by a renamed project loses to the live one.
    /// </summary>
    public static string? FindTranscriptPath(string sessionId, string? cwd) => FindTranscriptPath(ProjectsDir, sessionId, cwd);

    internal static string? FindTranscriptPath(string projectsDir, string sessionId, string? cwd)
    {
        if (!Guid.TryParse(sessionId, out _) || !Directory.Exists(projectsDir)) return null;
        if (!string.IsNullOrEmpty(cwd))
        {
            var slug = System.Text.RegularExpressions.Regex.Replace(cwd, "[^A-Za-z0-9]", "-");
            var derived = Path.Combine(projectsDir, slug, sessionId + ".jsonl");
            if (File.Exists(derived)) return derived;
        }
        var copies = TranscriptCopies(projectsDir, sessionId);
        foreach (var copy in copies)
        {
            try
            {
                if (ReadTranscriptMeta(copy.FullName).Cwd is { } recorded && Directory.Exists(recorded)) return copy.FullName;
            }
            catch (Exception) { /* unreadable copy — try the next */ }
        }
        return copies.FirstOrDefault()?.FullName;
    }

    /// <summary>The working folder recorded in a transcript, or null when it has none.</summary>
    public static string? TranscriptCwd(string transcriptPath) => ReadTranscriptMeta(transcriptPath).Cwd;

    /// <summary>
    /// The folder a session started in, from the first records of its transcript. Reads only
    /// the head of the file, so scanning every project stays quick.
    /// </summary>
    public static string? TranscriptLaunchCwd(string transcriptPath)
    {
        try
        {
            var head = ReadChunk(transcriptPath, fromEnd: false, size: 64 * 1024);
            if (head is null) return null;
            foreach (var line in head.Split('\n'))
            {
                if (line.Length < 2 || !line.Contains("\"cwd\"")) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (GetStr(doc.RootElement, "cwd") is { } cwd) return cwd;
                }
                catch (JsonException) { /* the last line may be cut off */ }
            }
        }
        catch (Exception) { /* unreadable transcript */ }
        return null;
    }

    /// <summary>
    /// Find a session's working folder and name from its transcript, wherever it lives. Every
    /// copy is tried, most recently written first, and the first usable one wins: a stale copy
    /// whose folder was renamed away must not hide the copy under the new name.
    /// </summary>
    public static Entry? FindSession(string sessionId) => FindSession(ProjectsDir, sessionId);

    internal static Entry? FindSession(string projectsDir, string sessionId)
    {
        foreach (var copy in TranscriptCopies(projectsDir, sessionId))
        {
            try
            {
                if (EntryFromTranscript(copy.FullName) is { } entry) return entry;
            }
            catch (Exception) { /* unreadable copy — try the next */ }
        }
        return null;
    }

    /// <summary>A resumable CLI session from a transcript file, or null for desktop sessions and vanished folders.</summary>
    private static Entry? EntryFromTranscript(string file)
    {
        var sessionId = Path.GetFileNameWithoutExtension(file);
        if (!Guid.TryParse(sessionId, out _)) return null;
        var (cwd, entrypoint, title) = ReadTranscriptMeta(file);
        if (cwd is null || !Directory.Exists(cwd)) return null;
        if (entrypoint is not null && entrypoint != "cli") return null;
        return new Entry(sessionId, cwd, title ?? Path.GetFileName(cwd.TrimEnd('\\', '/')));
    }

    /// <summary>
    /// Pull cwd / entrypoint / title from a transcript without reading the whole file: most
    /// records carry them, so the tail usually suffices and the head is the fallback. A
    /// record's cwd follows the session's shell as it changes directory, so prefer one that
    /// matches the project folder the transcript lives in: that is where the session started,
    /// and where it should resume.
    /// </summary>
    private static (string? Cwd, string? Entrypoint, string? Title) ReadTranscriptMeta(string path)
    {
        var projectSlug = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
        (string? Cwd, string? Entrypoint)? fallback = null;
        string? title = null;
        foreach (bool fromEnd in new[] { true, false })
        {
            var chunk = ReadChunk(path, fromEnd);
            if (chunk is null) continue;
            var lines = chunk.Split('\n');
            title ??= TitleIn(lines);
            for (int n = 0; n < lines.Length; n++)
            {
                var line = lines[fromEnd ? lines.Length - 1 - n : n];
                if (line.Length < 2 || !line.Contains("\"cwd\"")) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    string? cwd = GetStr(r, "cwd");
                    if (cwd is null) continue;
                    var entrypoint = GetStr(r, "entrypoint");
                    if (System.Text.RegularExpressions.Regex.Replace(cwd, "[^A-Za-z0-9]", "-") == projectSlug) return (cwd, entrypoint, title);
                    fallback ??= (cwd, entrypoint);
                }
                catch (JsonException) { /* partial line at chunk boundary */ }
            }
        }
        return (fallback?.Cwd, fallback?.Entrypoint, title);
    }

    /// <summary>
    /// What Claude Code calls a session: the name its user gave it, or else the title Claude wrote.
    /// Claude Code records them again as the session goes on, so the last ones count.
    /// </summary>
    private static string? TitleIn(string[] lines)
    {
        string? written = null;
        for (int n = lines.Length - 1; n >= 0; n--)
        {
            if (lines[n].Length > 4096 || !lines[n].Contains("-title\"")) continue;
            try
            {
                using var doc = JsonDocument.Parse(lines[n]);
                var r = doc.RootElement;
                if (GetStr(r, "type") == "custom-title" && GetStr(r, "customTitle") is { Length: > 0 } given) return given;
                if (GetStr(r, "type") == "ai-title" && GetStr(r, "aiTitle") is { Length: > 0 } title) written ??= title;
            }
            catch (JsonException) { /* cut off at the chunk's start */ }
        }
        return written;
    }

    private static string? GetStr(JsonElement r, string name) =>
        r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? ReadChunk(string path, bool fromEnd, int size = 256 * 1024)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long len = fs.Length;
        if (len == 0) return null;
        int take = (int)Math.Min(size, len);
        fs.Seek(fromEnd ? len - take : 0, SeekOrigin.Begin);
        var buf = new byte[take];
        int read = 0;
        while (read < take)
        {
            int n = fs.Read(buf, read, take - read);
            if (n == 0) break;
            read += n;
        }
        return System.Text.Encoding.UTF8.GetString(buf, 0, read);
    }

    // ------------------------------------------------------ named session set

    /// <summary>Deliberately remember the current CLI sessions for later relaunch.</summary>
    public static int SaveSet(IEnumerable<SessionInfo> live)
    {
        var entries = live
            .Where(s => s.Entrypoint == "cli" && !string.IsNullOrEmpty(s.SessionId))
            .Select(s => new Entry(s.SessionId, s.Cwd, s.Name))
            .ToList();
        if (entries.Count == 0) return 0;
        SafeFile.Save(SetPath, new SavedSet(DateTimeOffset.Now, entries));
        return entries.Count;
    }

    public static SavedSet? LoadSet() => SafeFile.Load<SavedSet>(SetPath);
}
