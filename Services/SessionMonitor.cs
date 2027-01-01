using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agmen.Models;

namespace Agmen.Services;

/// <summary>
/// Reads the live session registry (~/.claude/sessions/*.json), filters out
/// dead processes, and enriches each session with token usage tailed from its
/// transcript under ~/.claude/projects/.
/// </summary>
public sealed class SessionMonitor
{
    private readonly string _sessionsDir;
    private readonly string _projectsDir;
    private readonly Dictionary<string, UsageState> _usage = new();

    public SessionMonitor()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _sessionsDir = Path.Combine(home, ".claude", "sessions");
        _projectsDir = Path.Combine(home, ".claude", "projects");
    }

    public List<SessionInfo> Snapshot(Func<SessionInfo, bool>? include = null)
    {
        var result = new List<SessionInfo>();
        if (!Directory.Exists(_sessionsDir)) return result;

        foreach (var file in Directory.EnumerateFiles(_sessionsDir, "*.json"))
        {
            SessionInfo? info = TryParseRegistryFile(file);
            if (info is null || !IsProcessAlive(info) || include?.Invoke(info) == false) continue;
            // The session still counts without its usage or branch: tabs learn their session ids
            // from this list, and a tab that never does can't be resumed or reopened.
            try
            {
                EnrichWithUsage(info);
                (info.GitBranch, info.GitCommit) = GitInfoReader.Read(info.Cwd);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Write($"sessions: couldn't add details for {info.SessionId}: {ex.GetType().Name}: {ex.Message}");
            }
            result.Add(info);
        }

        // Drop usage state for sessions that disappeared, so memory doesn't grow.
        var liveIds = result.Select(r => r.SessionId).ToHashSet();
        foreach (var stale in _usage.Keys.Where(k => !liveIds.Contains(k)).ToList())
            _usage.Remove(stale);

        return result
            // If two registry files ever claim the same session, keep the freshest.
            .GroupBy(s => s.SessionId)
            .Select(g => g.OrderByDescending(s => s.UpdatedAt).First())
            .OrderBy(s => s.IsDormant)
            .ThenByDescending(s => s.IsBusy)
            .ThenByDescending(s => s.LastActivity ?? s.UpdatedAt)
            .ToList();
    }

    /// <summary>
    /// Session ids that have a live process right now, read straight from the
    /// registry with no transcript work, so it is cheap enough to call before
    /// every launch to keep a conversation from being opened twice.
    /// </summary>
    public static HashSet<string> LiveSessionIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");
        if (!Directory.Exists(dir)) return ids;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            var info = TryParseRegistryFile(file);
            if (info is not null && !string.IsNullOrEmpty(info.SessionId) && IsProcessAlive(info))
                ids.Add(info.SessionId);
        }
        return ids;
    }

    /// <summary>
    /// The session a running Claude Code process registered, read from that process's own
    /// registry file. Null until it registers, or when the process has gone.
    /// </summary>
    public static string? RegisteredSessionId(int pid) => RegisteredSessionId(pid,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions"));

    internal static string? RegisteredSessionId(int pid, string sessionsDir)
    {
        if (pid <= 0) return null;
        var path = Path.Combine(sessionsDir, pid + ".json");
        if (!File.Exists(path)) return null;
        var info = TryParseRegistryFile(path);
        return info is not null && info.Pid == pid && info.SessionId.Length > 0 && IsProcessAlive(info) ? info.SessionId : null;
    }

    /// <summary>
    /// Running Claude Code processes that have a key file but no registry
    /// entry. This is what a session looks like when it inherited Claude
    /// Code's CLAUDE_CODE_CHILD_SESSION marker (launched from inside another
    /// Claude session): transcript saving is off and it never registers. Its
    /// session id is unknown, so callers should be careful about resuming
    /// sessions that may already be open.
    /// </summary>
    public int UnregisteredLiveCount(Func<int, bool>? include = null)
    {
        if (!Directory.Exists(_sessionsDir)) return 0;
        var registered = new HashSet<int>();
        foreach (var f in Directory.EnumerateFiles(_sessionsDir, "*.json"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(f), out var p)) registered.Add(p);

        int count = 0;
        foreach (var f in Directory.EnumerateFiles(_sessionsDir, "*.key"))
        {
            var first = Path.GetFileName(f).Split('.')[0];
            if (!int.TryParse(first, out var pid) || registered.Contains(pid) || include?.Invoke(pid) == false) continue;
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (!proc.HasExited && proc.ProcessName.Contains("claude", StringComparison.OrdinalIgnoreCase))
                    count++;
            }
            catch (Exception) { /* dead pid — stale key file */ }
        }
        return count;
    }

    private static SessionInfo? TryParseRegistryFile(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            return new SessionInfo
            {
                Pid = r.TryGetProperty("pid", out var pid) ? pid.GetInt32() : 0,
                SessionId = GetString(r, "sessionId"),
                Cwd = GetString(r, "cwd"),
                Name = GetString(r, "name"),
                Entrypoint = GetString(r, "entrypoint"),
                Status = GetString(r, "status"),
                Version = GetString(r, "version"),
                StartedAt = GetEpochMs(r, "startedAt"),
                UpdatedAt = GetEpochMs(r, "updatedAt"),
                StatusSince = GetEpochMs(r, r.TryGetProperty("statusUpdatedAt", out _) ? "statusUpdatedAt" : "updatedAt"),
            };
        }
        catch (Exception)
        {
            // Truncated/partial write or malformed file — skip this cycle.
            return null;
        }
    }

    private static string GetString(JsonElement r, string name) =>
        r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static DateTimeOffset GetEpochMs(JsonElement r, string name) =>
        r.TryGetProperty(name, out var v) && v.TryGetInt64(out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : DateTimeOffset.MinValue;

    // Executables a Claude Code CLI can run as. The registry file is written by
    // the CLI itself, so a PID that now belongs to anything else has been reused.
    private static readonly HashSet<string> CliProcessNames =
        new(StringComparer.OrdinalIgnoreCase) { "claude", "node", "bun" };

    private static bool IsProcessAlive(SessionInfo info)
    {
        if (info.Pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(info.Pid);
            bool exited;
            try
            {
                exited = p.HasExited;
            }
            catch (Win32Exception)
            {
                // The PID exists but can't be opened ("Access is denied"). Same-user
                // processes, even elevated ones, open fine, so this is a protected
                // or system process that reused a dead session's PID, or at most a
                // Claude CLI running under another account. ProcessName needs no
                // handle, so it can't throw the same way.
                return CliProcessNames.Contains(p.ProcessName);
            }
            if (exited) return false;
            // Guard against PID reuse: the process must have started at (or
            // before) the session's own start time, within a small tolerance.
            try
            {
                if (p.StartTime.ToUniversalTime() > info.StartedAt.UtcDateTime.AddSeconds(30))
                    return false;
            }
            catch (Exception)
            {
                // Access denied to StartTime — accept on PID existence alone.
            }
            return true;
        }
        catch (ArgumentException) { return false; }          // no process with that PID
        catch (InvalidOperationException) { return false; }  // it exited while we looked
    }

    // ---------------------------------------------------------------------
    // Transcript usage tailing
    // ---------------------------------------------------------------------

    internal sealed class UsageState
    {
        public string? TranscriptPath;
        public long Offset;
        public long OutputTokens;
        public long ContextTokens;
        /// <summary>New input over the whole session, and input read again from the cache.</summary>
        public long InputTokens, CachedTokens;
        /// <summary>The reply counted last. Claude Code writes one line for each block of a reply, each with the usage so far.</summary>
        public string? MessageId;
        public (long Input, long Cached, long Output) Message;
        public string? Model;
        public string? Slug;
        public DateTimeOffset? LastActivity;
        public DateTime LastPathSearch = DateTime.MinValue;
        public bool Failed;
        public readonly SentFileReader Sent = new();
    }

    private void EnrichWithUsage(SessionInfo info)
    {
        if (!_usage.TryGetValue(info.SessionId, out var state))
            _usage[info.SessionId] = state = new UsageState();

        state.TranscriptPath ??= LocateTranscript(info, state);
        if (state.TranscriptPath is not null)
        {
            try { TailTranscript(state); }
            catch (IOException) { /* transient share violation — retry next tick */ }
            catch (Exception ex)
            {
                // One transcript Agmen can't read must never stop every tab's status: the
                // session keeps its last usage figures, and the log says why, once.
                if (!state.Failed) Log.Write($"usage: couldn't read {state.TranscriptPath}: {ex.GetType().Name}: {ex.Message}");
                state.Failed = true;
            }
        }

        info.OutputTokens = state.OutputTokens;
        info.ContextTokens = state.ContextTokens;
        info.ContextWindow = Agents.ClaudeContext.Window(state.Model, info.Version, state.ContextTokens);
        info.InputTokens = state.InputTokens;
        info.CachedTokens = state.CachedTokens;
        info.Model = state.Model;
        info.Slug = state.Slug;
        info.LastActivity = state.LastActivity;
        info.SentFiles = state.Sent.Files;
    }

    private string? LocateTranscript(SessionInfo info, UsageState state)
    {
        // Fast path: the project folder slug is the cwd with every
        // non-alphanumeric character replaced by '-'.
        var slug = Regex.Replace(info.Cwd, "[^A-Za-z0-9]", "-");
        var derived = Path.Combine(_projectsDir, slug, info.SessionId + ".jsonl");
        if (File.Exists(derived)) return derived;

        // Fallback: search all project folders, at most once per minute. A renamed project can
        // leave a stale copy in its old folder, so take the copy RestoreService would resume.
        if (DateTime.UtcNow - state.LastPathSearch < TimeSpan.FromMinutes(1)) return null;
        state.LastPathSearch = DateTime.UtcNow;
        try { return RestoreService.FindTranscriptPath(_projectsDir, info.SessionId, cwd: null); }
        catch (Exception) { return null; }
    }

    /// <summary>How much of a transcript is read at a time. Transcripts grow past 2 GB, more than one array holds.</summary>
    internal const int TranscriptChunk = 4 << 20;
    /// <summary>A line longer than this is a huge tool result, never a usage record; it's skipped unread.</summary>
    internal const int LongestUsageLine = 16 << 20;
    private static readonly byte[] UsageKey = "\"usage\""u8.ToArray();

    private static void TailTranscript(UsageState state) => TailTranscript(state.TranscriptPath!, state);

    /// <summary>
    /// Read what was added to the transcript since the last call, in chunks, and apply its usage
    /// records and the files it sent the user. Only complete lines are taken: a partial last line is left for the next call.
    /// </summary>
    internal static void TailTranscript(string path, UsageState state)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        if (fs.Length < state.Offset) // file replaced/truncated
        {
            state.Offset = 0;
            state.Sent.Reset();
        }
        if (fs.Length == state.Offset) return;          // nothing new

        fs.Seek(state.Offset, SeekOrigin.Begin);
        var chunk = new byte[TranscriptChunk];
        var line = new MemoryStream();
        bool skipping = false;   // inside a line too long to be a usage record
        long position = state.Offset;
        int n;
        while ((n = fs.Read(chunk, 0, chunk.Length)) > 0)
        {
            int start = 0;
            while (start < n)
            {
                int newline = Array.IndexOf(chunk, (byte)'\n', start, n - start);
                int end = newline < 0 ? n : newline;
                if (!skipping)
                {
                    line.Write(chunk, start, end - start);
                    if (line.Length > LongestUsageLine)
                    {
                        skipping = true;
                        line.SetLength(0);
                    }
                }
                if (newline < 0) break;
                if (!skipping)
                {
                    var complete = line.GetBuffer().AsSpan(0, (int)line.Length);
                    ApplyUsageLine(complete, state);
                    state.Sent.Read(complete);
                }
                skipping = false;
                line.SetLength(0);
                start = newline + 1;
                state.Offset = position + start;   // past this complete line
            }
            position += n;
        }
    }

    private static void ApplyUsageLine(ReadOnlySpan<byte> line, UsageState state)
    {
        if (line.Length < 2 || line.IndexOf(UsageKey) < 0) return;
        try { ApplyUsageLine(Encoding.UTF8.GetString(line), state); }
        catch (JsonException) { /* not a well-formed record — ignore */ }
    }

    private static void ApplyUsageLine(string line, UsageState state)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (!root.TryGetProperty("message", out var msg)) return;
        if (!msg.TryGetProperty("usage", out var usage)) return;
        if (root.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(ts.GetString(), out var when))
            state.LastActivity = when;
        // Claude Code writes its own notices, such as an API error, as replies of a made-up model that used nothing.
        var model = msg.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        if (model == "<synthetic>") return;

        long input = GetLong(usage, "input_tokens");
        long cacheCreate = GetLong(usage, "cache_creation_input_tokens");
        long cacheRead = GetLong(usage, "cache_read_input_tokens");
        long output = GetLong(usage, "output_tokens");

        var id = msg.TryGetProperty("id", out var mid) && mid.ValueKind == JsonValueKind.String ? mid.GetString() : null;
        var before = id is not null && id == state.MessageId ? state.Message : default;
        state.MessageId = id;
        state.Message = (input + cacheCreate, cacheRead, output);
        state.InputTokens += input + cacheCreate - before.Input;
        state.CachedTokens += cacheRead - before.Cached;
        state.OutputTokens += output - before.Output;
        // The most recent request's total input approximates current context size.
        state.ContextTokens = input + cacheCreate + cacheRead;

        state.Model = model ?? state.Model;
        if (root.TryGetProperty("slug", out var s) && s.ValueKind == JsonValueKind.String)
            state.Slug = s.GetString();
    }

    private static long GetLong(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
}
