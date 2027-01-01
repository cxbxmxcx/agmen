using Agmen.Hosting;

namespace Agmen.Tests;

/// <summary>
/// The History tab's trees: a session comes back with the sessions that were under it, in their
/// old order, whether they closed with it or before it; sessions closed from under a tab that is
/// still open belong to that tab; and a damaged history can't loop or lose a session.
/// </summary>
internal static class HistoryTreeChecks
{
    internal static void Run()
    {
        var now = DateTimeOffset.Now;
        HistoryEntry Entry(string title, Guid id, Guid? parent, DateTimeOffset closed, string agent = "claude", bool primary = false) =>
            new(id, agent, @"C:\work", "session-" + title, title, closed, parent, null, Primary: primary);

        // A lead closed with two workers under it, one of which had a worker of its own, plus a worker closed an hour earlier.
        Guid lead = Guid.NewGuid(), tests = Guid.NewGuid(), docs = Guid.NewGuid(), deep = Guid.NewGuid(), spike = Guid.NewGuid();
        // Closing writes a tree parents first, in the sidebar's order, newest first in the file.
        var history = new List<HistoryEntry>
        {
            Entry("lead", lead, null, now),
            Entry("tests", tests, lead, now.AddMilliseconds(1), "codex"),
            Entry("deep", deep, tests, now.AddMilliseconds(2)),
            Entry("docs", docs, lead, now.AddMilliseconds(3), "antigravity"),
            Entry("spike", spike, lead, now.AddHours(-1)),
        };
        var families = HistoryTree.Build(history, new HashSet<Guid>());
        Check(families.Count == 1 && families[0].OpenParent is null && families[0].Tops.Single().Entry.Title == "lead",
            "A closed tree should be one family under its top session.");
        var top = families[0].Tops[0];
        Check(top.Children.Select(c => c.Entry.Title).SequenceEqual(["tests", "docs", "spike"]),
            "Children should keep the order they had in the sidebar.");
        Check(top.Subtree().Select(e => e.Title).SequenceEqual(["lead", "tests", "deep", "docs", "spike"]),
            "Reopening a tree should list each parent before its children.");
        Check(top.Children[0].ClosedWithParent && top.Children[0].Children.Single().ClosedWithParent && !top.Children[2].ClosedWithParent,
            "Sessions closed with their parent should be told apart from ones closed before it.");

        // Workers closed from under a session that is still open go back under it, in one family.
        Guid open = Guid.NewGuid(), first = Guid.NewGuid(), second = Guid.NewGuid();
        var underOpen = new List<HistoryEntry>
        {
            Entry("second", second, open, now.AddMinutes(-5)),
            Entry("first", first, open, now.AddMinutes(-30)),
        };
        families = HistoryTree.Build(underOpen, new HashSet<Guid> { open });
        Check(families.Count == 1 && families[0].OpenParent == open && families[0].Tops.Count == 2,
            "Sessions closed from under an open tab should be one family under that tab.");

        // A tab that switched agents: its earlier conversation shares its id. Children closed with the tab belong to the
        // conversation it closed with; one closed before the switch belongs to the earlier conversation.
        Guid tab = Guid.NewGuid(), withTab = Guid.NewGuid(), beforeSwitch = Guid.NewGuid();
        var switched = new List<HistoryEntry>
        {
            Entry("tab-now", tab, null, now, "antigravity"),
            Entry("with-tab", withTab, tab, now.AddMilliseconds(1)),
            Entry("tab-before", tab, null, now.AddHours(-2), "claude"),
            Entry("before-switch", beforeSwitch, tab, now.AddHours(-3)),
        };
        families = HistoryTree.Build(switched, new HashSet<Guid>());
        var byTitle = families.SelectMany(f => f.All).ToDictionary(n => n.Entry.Title);
        Check(byTitle["with-tab"].Parent?.Entry.Title == "tab-now" && byTitle["before-switch"].Parent?.Entry.Title == "tab-before",
            "A child should belong to the conversation its tab had when the child closed.");
        // While that tab is open again, its closed children go under the open tab.
        families = HistoryTree.Build(switched.Where(e => e.Title != "tab-now").ToList(), new HashSet<Guid> { tab });
        Check(families.Single(f => f.OpenParent == tab).Tops.Select(n => n.Entry.Title).Order().SequenceEqual(["before-switch", "with-tab"]),
            "Children of a tab that is open again should go under the open tab.");

        // A damaged file: two sessions each claiming the other as parent, and one whose parent is unknown.
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), orphan = Guid.NewGuid();
        var damaged = new List<HistoryEntry>
        {
            Entry("a", a, b, now),
            Entry("b", b, a, now),
            Entry("orphan", orphan, Guid.NewGuid(), now.AddMinutes(-1)),
        };
        families = HistoryTree.Build(damaged, new HashSet<Guid>());
        var all = families.SelectMany(f => f.All).Select(n => n.Entry.Title).Order().ToList();
        Check(all.SequenceEqual(["a", "b", "orphan"]), "A loop of parents should neither hang nor drop or repeat a session.");
        Check(families.Single(f => f.Tops.Any(t => t.Entry.Title == "orphan")).Tops.Count == 1,
            "A session whose parent is gone should stand at the top of its own tree.");

        // The primary is a closed session like any other, with its children under it; the newest tree comes first.
        Guid primary = Guid.NewGuid(), helper = Guid.NewGuid();
        var withPrimary = new List<HistoryEntry>
        {
            Entry("Primary", primary, null, now.AddMinutes(1), primary: true),
            Entry("helper", helper, primary, now.AddMinutes(1).AddMilliseconds(1)),
        }.Concat(history).ToList();
        families = HistoryTree.Build(withPrimary, new HashSet<Guid>());
        Check(families[0].Tops.Single().Entry.Primary && families[0].Tops[0].Children.Single().Entry.Title == "helper"
              && families[1].Tops.Single().Entry.Title == "lead",
            "The primary's tree should come first when it closed last, with its children under it.");
    }

    private static void Check(bool condition, string failure)
    {
        if (!condition) throw new Exception(failure);
    }
}
