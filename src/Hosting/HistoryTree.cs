namespace Agmen.Hosting;

/// <summary>
/// Agmen's history arranged as the trees the sessions came from, so a session can come back with
/// the sessions that were under it. A session whose parent is open again belongs under that open
/// tab; one whose parent is neither in the history nor open stands at the top of its own tree.
/// </summary>
internal static class HistoryTree
{
    /// <summary>A session that closed within this time of the session above it closed together with it.</summary>
    internal static readonly TimeSpan Together = TimeSpan.FromSeconds(10);

    internal sealed class Node(HistoryEntry entry)
    {
        public HistoryEntry Entry { get; } = entry;
        public Node? Parent { get; internal set; }
        public List<Node> Children { get; } = new();

        /// <summary>It closed together with the session above it, rather than before it.</summary>
        public bool ClosedWithParent => Parent is { } p && (Entry.ClosedAt - p.Entry.ClosedAt).Duration() <= Together;

        /// <summary>Every session under this one, each parent before its children.</summary>
        public IEnumerable<Node> Below() => Children.SelectMany(c => c.Below().Prepend(c));

        /// <summary>This session and every session under it, parents first: what reopening its tree reopens.</summary>
        public List<HistoryEntry> Subtree() => Below().Prepend(this).Select(n => n.Entry).ToList();
    }

    /// <summary>The top sessions of one tree and everything under them.</summary>
    internal sealed class Family
    {
        /// <summary>The open tab the top sessions were under, and go back under; null when the top session is closed itself.</summary>
        public Guid? OpenParent { get; init; }
        public List<Node> Tops { get; } = new();
        public IEnumerable<Node> All => Tops.SelectMany(t => t.Below().Prepend(t));
        public DateTimeOffset Latest => All.Max(n => n.Entry.ClosedAt);
    }

    /// <param name="history">Agmen's history, newest first, without the sessions that are open again.</param>
    /// <param name="openTabs">The ids of the tabs open now.</param>
    /// <returns>The trees, the one closed most recently first.</returns>
    internal static List<Family> Build(IReadOnlyList<HistoryEntry> history, IReadOnlySet<Guid> openTabs)
    {
        var nodes = history.Select(e => new Node(e)).ToList();
        foreach (var node in nodes) node.Parent = FindParent(node, nodes, openTabs);

        // A damaged file can hold a loop of parents. Each loop is broken at the first of its sessions met here.
        foreach (var node in nodes)
        {
            var seen = new HashSet<Node>();
            for (var p = node.Parent; p is not null && seen.Add(p); p = p.Parent)
                if (p == node)
                {
                    node.Parent = null;
                    break;
                }
        }
        // In the history's own order: a tree that closed together was written parents first, in the sidebar's order.
        foreach (var node in nodes) node.Parent?.Children.Add(node);

        var families = new List<Family>();
        var underOpen = new Dictionary<Guid, Family>();
        foreach (var top in nodes.Where(n => n.Parent is null))
        {
            if (top.Entry.ParentId is { } parent && openTabs.Contains(parent))
            {
                if (!underOpen.TryGetValue(parent, out var family))
                {
                    underOpen[parent] = family = new Family { OpenParent = parent };
                    families.Add(family);
                }
                family.Tops.Add(top);
                continue;
            }
            var own = new Family();
            own.Tops.Add(top);
            families.Add(own);
        }
        return families.OrderByDescending(f => f.Latest).ToList();
    }

    private static Node? FindParent(Node node, List<Node> nodes, IReadOnlySet<Guid> openTabs)
    {
        if (node.Entry.ParentId is not { } id || id == node.Entry.TabId || openTabs.Contains(id)) return null;
        var candidates = nodes.Where(n => n != node && n.Entry.TabId == id).ToList();
        // A tab can be in the history more than once, such as with its conversation from before it switched
        // agents. A child belongs to the one that was still open when the child closed.
        return candidates.Where(n => n.Entry.ClosedAt >= node.Entry.ClosedAt - Together).MinBy(n => n.Entry.ClosedAt)
               ?? candidates.MaxBy(n => n.Entry.ClosedAt);
    }
}
