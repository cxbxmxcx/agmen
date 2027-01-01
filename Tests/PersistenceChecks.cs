using System.IO;
using System.Text.Json;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Services;

namespace Agmen.Tests;

internal static class PersistenceChecks
{
    internal static void Run()
    {
        var id = Guid.NewGuid();
        var cwd = AppPaths.DataDir;
        var legacy = new { Tabs = new[] { new { Id = id, Cwd = cwd, SessionId = "native", Title = "old", Ended = true } } };
        File.WriteAllText(AppPaths.PathOf("workspace.json"), JsonSerializer.Serialize(legacy));
        var state = WorkspaceStore.Load();
        if (state.Tabs.Single() is not { HandoffId: null, SessionId: "native" } old || old.Id != id)
            throw new Exception("Existing workspaces must open without a handoff.");

        Guid history = Guid.NewGuid();
        var continuation = old with { HandoffId = history, Agent = "antigravity", SessionId = null };
        var child = new SavedTab(Guid.NewGuid(), cwd, null, "fork", true, ParentId: id, HandoffId: history, WorksForParent: true);
        state.Tabs = [continuation, child];
        state.PrimaryHandoffs = new() { ["antigravity"] = history };
        WorkspaceStore.Save(state);
        var restored = WorkspaceStore.Load();
        if (!restored.Tabs.SequenceEqual(state.Tabs) || restored.PrimaryHandoffs?["antigravity"] != history)
            throw new Exception("Workspace restore lost a handoff or its place in the tree.");

        var closed = new HistoryEntry(id, "antigravity", cwd, "", "continuation", DateTimeOffset.Now, HandoffId: history);
        var alternate = closed with { TabId = child.Id, ParentId = id };
        SessionHistory.Record([closed, alternate]);
        var reopened = SessionHistory.Load();
        if (!reopened.SequenceEqual(new[] { closed, alternate })
            || !HistoryTree.Build(reopened, new HashSet<Guid>()).Single().Tops.Single().Subtree().SequenceEqual([closed, alternate]))
            throw new Exception("Closed tabs lost their independent identities before their first native session IDs arrived.");
        SessionHistory.Forget([closed]);
        if (!SessionHistory.Load().SequenceEqual([alternate])) throw new Exception("Reopening one tab removed another handoff.");

        var owner = new HostedTab(cwd, null);
        var branch = new HostedTab(cwd, "native-agy", agent: AgentKind.Antigravity) { ParentId = owner.Id, HandoffId = history };
        restored.RememberNativeHandoff(branch);
        WorkspaceStore.Save(restored);
        var later = WorkspaceStore.Load();
        if (later.HandoffForNative(branch.Agent, branch.SessionId, owner) != history
            || later.HandoffForNative(branch.Agent, branch.SessionId, null) != history
            || later.HandoffForNative(AgentKind.Claude, branch.SessionId, null) != null)
            throw new Exception("Reopening a native session must reconnect its own provider's original handoff.");
        var allowed = true;
        try { later.HandoffForNative(branch.Agent, branch.SessionId, new HostedTab(cwd, null)); }
        catch (InvalidOperationException) { allowed = false; }
        if (allowed) throw new Exception("A different branch must not inherit a closed sibling's handoff through native resume.");
        CheckDamage(later);
        CheckHistoryLimit(closed);
    }

    /// <summary>A damaged file gives way to what was saved before it, and nothing overwrites that by mistake.</summary>
    private static void CheckDamage(WorkspaceState state)
    {
        var path = AppPaths.PathOf("workspace.json");
        state.LastFolder = "first";
        WorkspaceStore.Save(state);
        state.LastFolder = "second";
        WorkspaceStore.Save(state);
        var written = File.GetLastWriteTimeUtc(path);
        WorkspaceStore.Save(state);
        Expect(File.GetLastWriteTimeUtc(path) == written && WorkspaceStore.Load().LastFolder == "second", "saving the same workspace again changed it");
        foreach (var damaged in new[] { "", "{ \"Tabs\": [", new string('\0', 200) })
        {
            File.WriteAllText(path, damaged);
            for (int start = 0; start < 2; start++)   // also when Agmen stops before it saves again
                Expect(WorkspaceStore.Load() is { LastFolder: "first" } last && last.Tabs.Count == state.Tabs.Count, "a damaged workspace didn't come back from its backup");
            Expect(File.ReadAllText(path + ".corrupt") == damaged, "a damaged workspace wasn't kept");
        }
        // Held by another program for a moment, or for good: that isn't an empty workspace.
        WorkspaceStore.Save(state);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Expect(WorkspaceStore.Load().Tabs.Count == state.Tabs.Count, "a workspace another program holds came back empty");
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Delay(120).ContinueWith(_ => held.Dispose());
        Expect(WorkspaceStore.Load().LastFolder == "second", "a workspace held for a moment wasn't read");
        release.Wait();
        File.Delete(path);
        Expect(WorkspaceStore.Load().Tabs.Count == 0 && WorkspaceStore.FirstRun, "a workspace the user deleted came back");
        Expect(!Directory.EnumerateFiles(AppPaths.DataDir, "*.tmp").Any(), "a save left its temporary file");

        // Settings someone keeps elsewhere and links to stay a link. Windows lets only some users make one.
        string real = AppPaths.PathOf("real.json"), link = AppPaths.PathOf("link.json");
        File.WriteAllText(real, "{}");
        try { File.CreateSymbolicLink(link, real); }
        catch (IOException) { return; }
        SafeFile.Write(link, "{ \"a\": 1 }");
        Expect(File.ResolveLinkTarget(link, true)?.FullName == real && File.ReadAllText(real) == "{ \"a\": 1 }", "a linked file was replaced");
    }

    private static void CheckHistoryLimit(HistoryEntry closed)
    {
        // An agent this version doesn't run has its sessions kept, without taking the place of others.
        var retired = Enumerable.Range(0, 20).Select(i => closed with { TabId = Guid.NewGuid(), Agent = "kimi", SessionId = $"k-{i}" }).ToList();
        SessionHistory.Record(retired);
        SessionHistory.Record(Enumerable.Range(0, 320).Select(i => closed with { TabId = Guid.NewGuid(), Agent = "codex", SessionId = $"c-{i}" }).ToList());
        var all = SessionHistory.Load();
        Expect(all.Count(e => e.Agent == "codex") == 300 && all.Count(e => e.Agent == "kimi") == 20, "the history kept the wrong sessions");
        SessionHistory.Forget(all);
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new Exception($"Persistence check failed: {message}.");
    }
}
