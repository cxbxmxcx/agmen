using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Agmen.Agents;
using Agmen.Hosting;
using Agmen.Orchestration;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>Opt-in WPF/ConPTY checks using local sleeping processes in place of agent CLIs.</summary>
internal static class NativeConversationChecks
{
    internal static void Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Load the actual workspace styles without starting the tray app, monitor or control pipe.
        app.Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/Agmen;component/Theme.xaml") };
        ExceptionDispatchInfo? failure = null;
        app.Dispatcher.InvokeAsync(async () =>
        {
            WorkspaceWindow? workspace = null;
            try
            {
                Restore();
                workspace = new WorkspaceWindow { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                workspace.Show();
                await Exercise(workspace);
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { workspace?.ShutdownTabs(); app.Shutdown(); }
        });
        app.Run();
        failure?.Throw();
    }

    /// <summary>
    /// What comes back from a saved workspace: a session whose folder is gone keeps its place, and
    /// one of an agent this version doesn't run stays closed, in the history, without its children.
    /// </summary>
    private static void Restore()
    {
        string cwd = AppPaths.DataDir;
        var unsupported = new SavedTab(Guid.NewGuid(), cwd, "session_kimi", "old kimi", false, Agent: "kimi");
        var child = new SavedTab(Guid.NewGuid(), cwd, "its-child", "child", true, ParentId: unsupported.Id);
        var gone = new SavedTab(Guid.NewGuid(), Path.Combine(cwd, "unplugged"), "on-a-drive", "elsewhere", false, Agent: "codex");
        WorkspaceStore.Save(new WorkspaceState { Tabs = [unsupported, child, gone], PrimaryAgent = "kimi" });
        var ws = new WorkspaceWindow { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        string? told = null;
        ws.BackgroundNotice += text => told = text;
        try
        {
            ws.Show();
            Check(ws.RestoreSavedTabs() == 2 && ws.Tabs.All(t => t.Agent != AgentKind.Claude || t.Title == "child"),
                "A session of an agent Agmen doesn't run came back as another agent's.");
            Check(told?.Contains("Kimi Code") == true && told.Contains("'old kimi'"), "The user wasn't told which session stayed closed.");
            Check(SessionHistory.Load().Any(e => e is { Agent: "kimi", SessionId: "session_kimi", Title: "old kimi" }),
                "A session that can't open wasn't kept in the history.");
            var tab = ws.Tabs.Single(t => t.Id == gone.Id);
            Check(tab is { IsEnded: true, SessionId: "on-a-drive", StateNote: "its folder is gone" } && tab.Terminal is null,
                "A session whose folder is gone must keep its place and say so.");
            Check(ws.ParentOf(ws.Tabs.Single(t => t.Id == child.Id)) is null, "A child of a session that stayed closed must go to the top.");
            ws.SaveNow();
            Check(WorkspaceStore.Load().Tabs.Any(t => t.Id == gone.Id), "Saving lost the session whose folder is gone.");
        }
        finally { ws.ShutdownTabs(); }
    }

    private static async Task Exercise(WorkspaceWindow ws)
    {
        string cwd = AppPaths.DataDir;
        var root = new HostedTab(cwd, null, knownTitle: "parent");
        ws.AddTab(root, false);
        var original = WorkspaceWindow.NewChildTab(root, AgentKind.Claude, cwd, "design", null, null, null, null);
        var claudePath = Path.Combine(cwd, "claude.jsonl");
        File.WriteAllText(claudePath, """{"type":"user","message":{"content":"original decision"}}""");
        var originalHistory = ConversationHistory.Capture(null, AgentKind.Claude, claudePath);
        var agy = WorkspaceWindow.NewContinuation(original, AgentKind.Antigravity, originalHistory);
        var agyPath = Path.Combine(cwd, "agy.jsonl");
        Guid? Branch(string marker)
        {
            File.WriteAllText(agyPath, JsonSerializer.Serialize(new { type = "PLANNER_RESPONSE", content = marker }));
            return ConversationHistory.Capture(agy.HandoffId, AgentKind.Antigravity, agyPath);
        }
        var design = WorkspaceWindow.NewContinuation(agy, AgentKind.Claude, Branch("private design"));
        var review = WorkspaceWindow.NewChildTab(root, AgentKind.Antigravity, cwd, "review", null, null, null, null,
            Branch("private review"));
        string sleeper = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")
            + " -NoProfile -NonInteractive -Command Start-Sleep -Seconds 60";
        foreach (var tab in new[] { design, review })
        {
            tab.StartTerminal(sleeper);
            var starting = ws.PublishWhenRunningAsync(tab, () => ws.AddTab(tab, select: tab == design), () => { });
            while (tab.CurrentPid == 0 && !starting.IsCompleted) await Task.Delay(10);
            var role = await ws.Orchestrator.HandleAsync("agmen:role", new(), [tab.CurrentPid]);
            await starting;
            Check((string?)role["role"] == "tab", "The staged process lost its first MCP role request.");
        }

        async Task<string> Call(HostedTab caller, string tool, JsonObject args)
        {
            var result = await ws.Orchestrator.HandleAsync(tool, args, [caller.CurrentPid]);
            Check((bool?)result["ok"] == true, $"{tool} failed: {result}");
            return result["text"]!.GetValue<string>();
        }
        async Task<string> Read(HostedTab caller) => JsonNode.Parse(await Call(caller, "read_handoff", new()))!["text"]!.GetValue<string>();
        var designHistory = await Read(design);
        var reviewHistory = await Read(review);
        Check(designHistory.Contains("original decision") && designHistory.Contains("private design") && !designHistory.Contains("private review"),
            "The Claude to Antigravity to Claude continuation lost its history or crossed into its sibling's branch.");
        Check(reviewHistory.Contains("original decision") && reviewHistory.Contains("private review") && !reviewHistory.Contains("private design"),
            "The second process did not receive its own fork.");

        var hit = JsonNode.Parse(await Call(design, "search_handoff", new() { ["query"] = "ORIGINAL decision" }))!["matches"]!.AsArray().Single()!;
        Check(hit["text"]!.GetValue<string>().Contains("original decision"), "The search tool did not find the first agent's work.");
        Check((int)JsonNode.Parse(await Call(design, "search_handoff", new() { ["query"] = "private review" }))!["total"]! == 0,
            "The search tool crossed into a sibling's branch.");

        await Call(design, "message_sibling", new() { ["sibling"] = review.Id.ToString(), ["message"] = "Review the two edge cases." });
        // Inspect the actual queued envelope without delivering keystrokes to a sleeping process.
        var outbox = (List<OutboxMessage>)typeof(HostedTab).GetField("_outbox", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(review)!;
        Check(outbox.Single().Text == "[From your sibling, design] Review the two edge cases." && design.QueuedCount == 0
            && root.QueuedCount == 0 && await Read(review) == reviewHistory, "Sibling sharing sent more than the selected excerpt.");

        int originalPid = design.CurrentPid;
        var failed = WorkspaceWindow.NewContinuation(design, AgentKind.Antigravity, design.HandoffId);
        failed.StartTerminal(Path.Combine(Environment.SystemDirectory, "cmd.exe") + " /d /c exit 9");
        try
        {
            await ws.PublishWhenRunningAsync(failed, () => ws.ReplaceTab(design, failed), () => { });
            throw new Exception("An immediately exiting process replaced the source.");
        }
        catch (InvalidOperationException) when (failed.IsEnded) { }
        design.Poll();
        Check(ws.SelectedTab == design && design.IsRunning && design.CurrentPid == originalPid && await Read(design) == designHistory,
            "A failed replacement lost the original process, selection or history.");

        ClosingTellsTheParent(ws, root);
        await ForkUnderPrimary(ws, design, Read);
    }

    /// <summary>A parent hears when the user takes away a child that still has its work, and only then.</summary>
    private static void ClosingTellsTheParent(WorkspaceWindow ws, HostedTab root)
    {
        var outbox = (List<OutboxMessage>)typeof(HostedTab).GetField("_outbox", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(root)!;
        int before = outbox.Count;
        HostedTab Child(string name, string? task)
        {
            var tab = WorkspaceWindow.NewChildTab(root, AgentKind.Claude, AppPaths.DataDir, name, task, null, null, null);
            ws.AddTab(tab, false);
            return tab;
        }
        ws.CloseTab(Child("idle", null));
        Check(outbox.Count == before, "Closing a child without open work isn't news to its parent.");
        ws.CloseTab(Child("api", "Check the API."));
        Check(outbox.Count == before + 1 && outbox[^1].Text.StartsWith("[Agmen] The user closed api before it finished your message (\"Check the API.\")."),
            "A parent wasn't told that the user closed its child.");
        var moved = Child("docs", "Write the docs.");
        ws.MoveUnder(moved, null);
        Check(outbox[^1].Text.StartsWith("[Agmen] The user moved docs to the top level before it finished") && moved.QueuedCount == 1,
            "A parent wasn't told that its child was moved away.");
        ws.CloseTab(moved);
        Check(outbox.Count == before + 2, "A child's former parent heard of it again.");
        outbox.RemoveRange(before, 2);
    }

    /// <summary>
    /// Fork a nested session under the primary through the real launch path, with a script that
    /// only waits standing in for Codex. The primary changes agents while the fork is starting.
    /// </summary>
    private static async Task ForkUnderPrimary(WorkspaceWindow ws, HostedTab source, Func<HostedTab, Task<string>> read)
    {
        if (!LoginEnvironment.PathFolders().Any(f => File.Exists(Path.Combine(f, "node.exe"))))
        {
            Console.WriteLine("Skipped the fork under the primary: node.exe isn't on PATH.");
            return;
        }
        Check(!ws.CanForkUnderPrimary(source), "The menu offered a fork under a primary that isn't open.");
        var primary = new HostedTab(PrimarySetup.Folder, null, isPrimary: true, agent: AgentKind.Claude) { IsCollapsed = true };
        ws.AddTab(primary, false);
        Check(ws.CanForkUnderPrimary(source) && !ws.CanForkUnderPrimary(primary) && !ws.CanForkUnderPrimary(null),
            "The menu offered the fork under the primary on the wrong cards.");
        // Build the card's real menu and run its Opened handlers without showing it.
        System.Windows.Controls.MenuItem ForkItem(HostedTab card)
        {
            ws.FocusTab(card);
            var menu = (System.Windows.Controls.ContextMenu)typeof(WorkspaceWindow)
                .GetMethod("BuildTabMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(ws, null)!;
            menu.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.ContextMenu.OpenedEvent));
            return menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(i => i.Header as string == "Fork under primary with context");
        }
        Check(ForkItem(source) is { Visibility: Visibility.Visible, IsEnabled: true } offered && offered.Items.Count == AgentProfiles.All.Count()
            && ForkItem(primary).Visibility == Visibility.Collapsed, "The card menu did not show the fork under the primary correctly.");
        ws.FocusTab(source);

        var bin = Path.Combine(AppPaths.DataDir, "codex-stand-in");
        var script = Path.Combine(bin, "node_modules", "@openai", "codex", "bin", "codex.js");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(Path.Combine(bin, "codex.cmd"), "@node \"%~dp0\\node_modules\\@openai\\codex\\bin\\codex.js\" %*");
        File.WriteAllText(script, "if (!process.argv.includes('--help')) { require('fs').writeFileSync(__dirname + '/' + process.pid + '.json', JSON.stringify(process.argv.slice(2))); setTimeout(() => {}, 60000); }");
        AgentCommand.TestFolder = bin;
        HostedTab? fork = null, switchedTab = null, tasked = null;
        try
        {
            // A first task can look like an option, and hold what cmd.exe would read: quotes and percent signs.
            const string task = "- say \"100%\"\n- keep %PATH%, C:\\temp\\ and --help";
            tasked = new HostedTab(source.Cwd, null, agent: AgentKind.Codex, knownTitle: "tasked") { InitialPrompt = task };
            Check(tasked.Start() is not null, "The stand-in for Codex wasn't found.");
            await ws.PublishWhenRunningAsync(tasked, () => ws.AddTab(tasked, select: true), () => { });
            string? Given() => Directory.GetFiles(Path.GetDirectoryName(script)!, "*.json").FirstOrDefault(f => new FileInfo(f).Length > 0);
            for (int i = 0; i < 200 && Given() is null; i++) await Task.Delay(50);
            var given = Given() is { } file ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(file))! : [];
            Check(given.Length > 2 && given[^2] == "--" && given[^1] == task, "The first task didn't reach the agent as it was written: " + string.Join(" | ", given.TakeLast(2)));

            Check(ws.ForkName(source, AgentKind.Codex) == "design-fork" && ws.ForkName(primary, AgentKind.Codex) == "codex-1", "A fork is named after its source.");
            var forking = ws.ForkWithContextAsync(source, AgentKind.Codex, source.Cwd, "design-fork", null, select: true, under: primary);
            Check(!forking.IsCompleted, "The fork was published before its process started.");
            var switched = WorkspaceWindow.NewContinuation(primary, AgentKind.Antigravity, null);
            ws.ReplaceTab(primary, switched);
            fork = await forking;
            Check(ws.ParentOf(fork) == switched && ws.ChildrenOf(source).Count == 0 && ws.DepthOf(fork) == 1 && fork.IsRunning,
                "The fork did not start as a direct child of the primary.");
            Check(fork.Cwd == source.Cwd && fork.SessionId is null && await read(fork) == await read(source),
                "The fork under the primary did not get its source's folder and conversation.");
            Check(ws.SelectedTab == fork && !switched.IsCollapsed, "The fork was not selected under an unfolded primary.");
            Check(ws.ForkName(source, AgentKind.Codex) == "design-fork-2" && ws.ForkName(fork, AgentKind.Codex) == "design-fork-2", "A second fork, and a fork of a fork, count on.");

            try
            {
                await ws.ForkWithContextAsync(source, AgentKind.Codex, source.Cwd, "codex-orphan", null,
                    under: new HostedTab(source.Cwd, null, knownTitle: "closed"));
                throw new Exception("A fork went under a tab that isn't open.");
            }
            catch (InvalidOperationException) { }
            Check(ws.Tabs.All(t => t.Title != "codex-orphan"), "A refused fork left its tab behind.");

            // Switch the source itself with the header's picker: same tab, new agent, all of its history.
            var items = ws.AgentMenu(source).Items.OfType<System.Windows.Controls.MenuItem>().Skip(1).ToList();
            Check(source.SwapBlockReason() is null && items.Count == AgentProfiles.All.Count()
                && items.Single(i => i.IsChecked).Header as string == AgentProfiles.DisplayName(source.Agent), "The agent picker is wrong.");
            var before = await read(source);
            var place = (source.Id, source.ParentId, source.Title, ws.Tabs.ToList().IndexOf(source));
            await ws.ContinueWithAsync(source, AgentKind.Codex);
            var now = ws.Tabs.Single(t => t.Id == source.Id);
            switchedTab = now;
            Check(now != source && now.Agent == AgentKind.Codex && now.IsRunning
                && (now.Id, now.ParentId, now.Title, ws.Tabs.ToList().IndexOf(now)) == place,
                "Switching agents did not replace the session in its own tab.");
            Check(now.SessionId is null && await read(now) == before && before.Contains("original decision") && before.Contains("private design"),
                "The new agent did not inherit what every earlier agent in the tab did.");
        }
        finally
        {
            AgentCommand.TestFolder = null;
            tasked?.Stop();
            fork?.Stop();
            switchedTab?.Stop();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
