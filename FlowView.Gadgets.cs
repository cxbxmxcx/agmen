using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Agmen.Flows;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;

namespace Agmen;

/// <summary>The gadgets above the board: numbers the run keeps track of, and their settings.</summary>
public partial class FlowView
{
    private const double TileWidth = 196;
    private static readonly Brush Mark = Frozen(0xFF7C9CF5), Track = Frozen(0xFF2A2A38);

    private string _gadgetsDrawn = "";

    private string StepName(string id) => id == FlowGadget.Session ? "This session" : Def.Node(id)?.Name ?? id;

    private void SelectGadget(string id)
    {
        (_node, _link, _gadget) = (null, null, id);
        InspectorScroll.ScrollToTop();
        Inspect();
        Refresh();
    }

    // ------------------------------------------------------------ the tiles

    private void FillGadgets()
    {
        var run = Flow!.Run;
        bool small = ActualHeight < 620;
        var want = small + _gadget + "|" + string.Join("|", Def.Gadgets.Select(g =>
            $"{g.Id};{g.Name};{g.InWords(Def, run)};{g.Show};{g.AtLimit};{g.Source};{g.Value(Def, run)};{run?.Gadgets.GetValueOrDefault(g.Id)?.Points.Count};"
            + (g.Show == "steps" ? string.Join(",", g.ByStep(Def, run).Select(p => $"{StepName(p.Step)}={p.Value}")) : "")));
        if (want == _gadgetsDrawn) return;
        _gadgetsDrawn = want;
        Gadgets.Children.Clear();
        GadgetBar.Visibility = Def.Gadgets.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var g in Def.Gadgets) Gadgets.Children.Add(Tile(g, run, small));
    }

    private Border Tile(FlowGadget g, FlowRun? run, bool small)
    {
        var value = g.Value(Def, run);
        var most = g.Most(run);
        bool full = most is { } m && value >= m;
        var body = new StackPanel();

        var top = new DockPanel();
        // In words as well as in color.
        if (full)
        {
            var said = Text(g.IsGoal ? "✓ reached" : "! at limit", 10.5, g.IsGoal ? Good : Bad, bold: true, margin: new Thickness(6, 0, 0, 0));
            DockPanel.SetDock(said, Dock.Right);
            top.Children.Add(said);
        }
        top.Children.Add(Text(g.Name, 11.5, Dim, trim: true));
        body.Children.Add(top);

        var number = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        number.Inlines.Add(new System.Windows.Documents.Run(value is { } v ? FlowGadget.Format(v) : "–") { FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = Bright });
        var rest = (most is { } limit ? $" of {FlowGadget.Format(limit)}" : "") + (g.Unit.Length > 0 ? " " + g.Unit : "");
        if (rest.Length > 0) number.Inlines.Add(new System.Windows.Documents.Run(rest) { FontSize = 11.5, Foreground = Dim });
        body.Children.Add(number);

        if (most is { } of) body.Children.Add(Bar((value ?? 0) / of, full ? g.IsGoal ? Good : Bad : Mark, new Thickness(0, 4, 0, 2)));

        // With little room the board comes first; the gadget's settings and its tooltip have the rest.
        if (small) { }
        else if (g.Show == "steps") ShareRows(body, g, run);
        else if (g.Show == "trend" && run?.Gadgets.GetValueOrDefault(g.Id) is { Points.Count: > 1 } r) body.Children.Add(Trend(r));

        var tile = new Border
        {
            Width = TileWidth, Background = CardFill, CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 7, 11, 9), Margin = new Thickness(0, 0, 8, 8),
            BorderThickness = new Thickness(1.2), BorderBrush = g.Id == _gadget ? Chosen : CardLine, Child = body, Cursor = Cursors.Hand, ToolTip = Details(g, run),
        };
        System.Windows.Automation.AutomationProperties.SetName(tile, $"{g.Name}: {g.InWords(Def, run)}");
        tile.MouseLeftButtonDown += (_, e) => { Focus(); SelectGadget(g.Id); e.Handled = true; };
        return tile;
    }

    private static Grid Bar(double share, Brush fill, Thickness margin)
    {
        share = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
        var bar = new Grid
        {
            Height = 5, Margin = margin,
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) } },
        };
        var track = new Border { Background = Track, CornerRadius = new CornerRadius(2.5) };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        if (share > 0) bar.Children.Add(new Border { Background = fill, CornerRadius = new CornerRadius(2.5), MinWidth = 4 });
        return bar;
    }

    /// <summary>Each step's part, largest first; what doesn't fit is one line of its own.</summary>
    private void ShareRows(StackPanel into, FlowGadget g, FlowRun? run)
    {
        var parts = g.ByStep(Def, run).Where(p => p.Value != 0).OrderByDescending(p => p.Value).Select(p => (Name: StepName(p.Step), p.Value)).ToList();
        if (parts.Count > 5) parts = [.. parts.Take(4), ($"{parts.Count - 4} others", parts.Skip(4).Sum(p => p.Value))];
        var largest = parts.Select(p => Math.Abs(p.Value)).DefaultIfEmpty(0).Max();
        foreach (var (name, value) in parts)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            var number = Text(FlowGadget.Format(value), 10.5, Bright, margin: new Thickness(6, 0, 0, 0));
            DockPanel.SetDock(number, Dock.Right);
            row.Children.Add(number);
            row.Children.Add(Text(name, 10.5, Dim, trim: true));
            into.Children.Add(row);
            into.Children.Add(Bar(Math.Max(0, value) / largest, Mark, new Thickness(0, 1, 0, 0)));
        }
    }

    /// <summary>The value over the run's time, from zero. It holds from one report to the next, so the line goes in steps.</summary>
    private static Canvas Trend(FlowReading r)
    {
        const double width = TileWidth - 26, height = 30;
        var (start, end) = (r.Points[0].At, r.Points[^1].At);
        double span = Math.Max(1, (end - start).TotalSeconds);
        double low = Math.Min(0, r.Points.Min(p => p.Value)), high = Math.Max(low + 1e-9, r.Points.Max(p => p.Value));
        Point At(FlowPoint p) => new((p.At - start).TotalSeconds / span * (width - 6) + 1, height - 3 - (p.Value - low) / (high - low) * (height - 7));
        var line = new Polyline { Stroke = Mark, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, Points = new PointCollection() };
        foreach (var p in r.Points.Select(At))
        {
            if (line.Points.Count > 0) line.Points.Add(new(p.X, line.Points[^1].Y));
            line.Points.Add(p);
        }
        var canvas = new Canvas { Width = width, Height = height, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        canvas.Children.Add(new Line { X1 = 0, X2 = width, Y1 = height - 1, Y2 = height - 1, Stroke = Track, StrokeThickness = 1 });
        canvas.Children.Add(line);
        var last = At(r.Points[^1]);
        var dot = new Ellipse { Width = 7, Height = 7, Fill = Mark, Stroke = CardFill, StrokeThickness = 1 };
        Canvas.SetLeft(dot, last.X - 3.5);
        Canvas.SetTop(dot, last.Y - 3.5);
        canvas.Children.Add(dot);
        return canvas;
    }

    private string Details(FlowGadget g, FlowRun? run)
    {
        var lines = new List<string> { $"{g.Name}: {g.InWords(Def, run)}" };
        lines.AddRange(g.ByStep(Def, run).Select(p => $"{StepName(p.Step)}: {p.Value.ToString("#,0.##", CultureInfo.CurrentCulture)}"));
        if (g.Source is FlowGadget.Tokens or FlowGadget.OutputTokens && run is not null)
        {
            var sum = run.Usage.Where(u => g.Takes(u.Key)).Aggregate(FlowUsage.None, (a, u) => a.Plus(u.Value));
            lines.Add($"{sum.Input:#,0} new input, {sum.Output:#,0} output. {sum.Cached:#,0} read again from the cache, not counted.");
        }
        if (g.Reported && run?.Gadgets.GetValueOrDefault(g.Id)?.Points.LastOrDefault() is { } last)
            lines.Add($"Last reported at {last.At.LocalDateTime:HH:mm} by {StepName(last.Step)}" + (last.Note.Length > 0 ? $": {last.Note}" : ""));
        return string.Join("\n", lines);
    }

    // ------------------------------------------------------------ adding and removing

    private void OnAddGadget(object sender, RoutedEventArgs e)
    {
        if (Flow is null) return;
        if (Def.Gadgets.Count >= FlowDefinition.MaxGadgets)
        {
            _ws.FlowNotice($"A workflow has at most {FlowDefinition.MaxGadgets} gadgets.");
            return;
        }
        var menu = new ContextMenu();
        Item(menu, "Tokens used", () => Add(new() { Name = "Tokens used", Source = FlowGadget.Tokens, Show = "steps" }), "New input and output of every step. Agmen counts them.");
        Item(menu, "Passes", () => Add(new() { Name = "Passes", Source = FlowGadget.Passes, Show = "steps" }), "How often each step had work. Agmen counts them.");
        Item(menu, "Credits spent", () => Add(new()
        {
            Name = "Credits spent", Unit = "credits", Required = true, Show = "steps",
            Instructions = "After everything you make that costs credits, add what it cost, as the service reports it.",
        }), "The steps report what they spend. Give it a limit to pause the run there.");
        Item(menu, "Progress toward a goal", () => Add(new()
        {
            Name = "Progress", Combine = FlowGadget.Latest, AtLimit = FlowGadget.Goal, Instructions = "Set the goal when you know how many there are, and the value each time one is done.",
        }), "The steps report how many are done, and how many there are.");
        Item(menu, "Another number", () => Add(new() { Name = "New gadget" }), "You say what it is, and when the steps report it.");
        Open(menu, (UIElement)sender);

        void Add(FlowGadget g)
        {
            for (int n = 2; Def.Gadgets.Any(o => o.Name == g.Name); n++) g.Name = System.Text.RegularExpressions.Regex.Replace(g.Name, @" \d+$", "") + " " + n;
            g.Id = FlowDefinition.FreeId(g.Name, Def.Gadgets.Select(o => o.Id), "gadget");
            // Tied to the selected step, when there is one.
            if (g.Reported && Def.Node(_node) is { IsSession: true } node) g.Steps.Add(node.Id);
            Def.Gadgets.Add(g);
            Edited();
            SelectGadget(g.Id);
        }
    }

    private void DeleteGadget(string id)
    {
        if (Def.Gadget(id) is not { } g || !_ws.FlowConfirm($"Remove the gadget {g.Name}?", "Remove a gadget")) return;
        Def.Gadgets.Remove(g);
        // Added again, or put back by the session, it starts over.
        Flow!.Run?.Gadgets.Remove(id);
        _gadget = null;
        Edited();
        Inspect();
    }

    // ------------------------------------------------------------ its settings

    private void InspectGadget(FlowGadget g)
    {
        Box(Inspector, "Name", g.Name, v => { if (v.Trim().Length > 0) g.Name = v.Trim(); });
        Inspector.Children.Add(Pair(
            Labeled("Where the number comes from", Choice(SourceName(g.Source), () => FlowGadget.Sources.Select(s => (s, SourceName(s))).ToList(), v =>
            {
                g.Source = v;
                Reworded();
                Inspect();
            })),
            Labeled("Shown as", Choice(ShapeName(g.Show), () => FlowGadget.Shapes.Select(s => (s, ShapeName(s))).ToList(), v =>
            {
                g.Show = v;
                Reworded();
                Inspect();
            }))));
        if (g.Source is FlowGadget.Tokens or FlowGadget.OutputTokens)
            Inspector.Children.Add(Text("Counted from the agents' own records, sessions under a step included. What a model reads again from its cache isn't in the number; hover the gadget to see it. "
                + "Antigravity doesn't record its tokens, and Claude's own subagents aren't counted.", 11, Dim, margin: new Thickness(0, 5, 0, 0), wrap: true));

        Inspector.Children.Add(Heading("Steps that feed it"));
        Inspector.Children.Add(Text(g.Steps.Count == 0 ? "None chosen, so every step does." : "Only these.", 11, Dim, wrap: true));
        var list = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        foreach (var id in Def.Nodes.Where(n => n.IsSession).Select(n => n.Id).Append(FlowGadget.Session))
        {
            var box = new CheckBox { Content = new TextBlock { Text = StepName(id) }, IsChecked = g.Steps.Contains(id) };
            box.Click += (_, _) =>
            {
                g.Steps.Remove(id);
                if (box.IsChecked == true) g.Steps.Add(id);
                Reworded();
                Inspect();
            };
            list.Children.Add(box);
        }
        Inspector.Children.Add(list);

        if (g.Reported)
        {
            Box(Inspector, "When and how they update it", g.Instructions, v => g.Instructions = v, lines: 3);
            Inspector.Children.Add(Pair(
                Labeled("Unit", Input(g.Unit, v => g.Unit = v.Trim())),
                Labeled("The number is", Choice(g.Combine == FlowGadget.Latest ? "The latest report" : "The sum of all", () => [(FlowGadget.Sum, "The sum of what the steps report"), (FlowGadget.Latest, "The latest report")], v =>
                {
                    g.Combine = v;
                    Reworded();
                    Inspect();
                }))));
            var must = new CheckBox { Content = "A step must report before it finishes", IsChecked = g.Required, Margin = new Thickness(0, 9, 0, 0) };
            must.Click += (_, _) => { g.Required = must.IsChecked == true; Reworded(); };
            Inspector.Children.Add(must);
        }

        Inspector.Children.Add(Pair(
            Labeled(g.IsGoal ? "Goal" : "Limit", LimitBox(g)),
            Labeled("When it gets there", Choice(AtName(g.AtLimit), () => new[] { FlowGadget.Pause, FlowGadget.Warn, FlowGadget.Goal }.Select(s => (s, AtName(s))).ToList(), v =>
            {
                g.AtLimit = v;
                Reworded();
                Inspect();
            }))));
        Inspector.Children.Add(Text(g.IsGoal ? "Leave it empty when a step sets the goal during the run."
            : g.AtLimit == FlowGadget.Pause ? "Then no new step starts until you go on. A step that is already working finishes its pass" + (g.Reported ? ", and is told not to add more." : ".")
            : "Then you get a notice, and the run goes on.", 11, Dim, margin: new Thickness(0, 4, 0, 0), wrap: true));

        var remove = new Button { Content = "Remove this gadget", Style = (Style)FindResource("Quiet"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 18, 0, 0) };
        remove.Click += (_, _) => DeleteGadget(g.Id);
        Inspector.Children.Add(remove);

        static string SourceName(string s) => s switch { FlowGadget.Tokens => "Tokens used", FlowGadget.OutputTokens => "Output tokens", FlowGadget.Passes => "Passes", _ => "The steps report it" };
        static string ShapeName(string s) => s switch { "steps" => "Each step's part", "trend" => "A trend", _ => "The number" };
        static string AtName(string s) => s switch { FlowGadget.Warn => "Tell me", FlowGadget.Goal => "It's a goal", _ => "Pause the run" };
    }

    private System.Windows.Controls.TextBox LimitBox(FlowGadget g)
    {
        var box = Input(g.Limit?.ToString(CultureInfo.CurrentCulture) ?? "", v =>
        {
            // Keep the last good limit while the text isn't a number, and show that it isn't taken.
            if (v.Trim().Length == 0) g.Limit = null;
            else if (Read(v) is { } n) g.Limit = n;
        });
        box.ToolTip = "Empty means none";
        box.TextChanged += (_, _) => box.Foreground = box.Text.Trim().Length == 0 || Read(box.Text) is not null ? Bright : Bad;
        return box;

        static double? Read(string s) => double.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var n) && n > 0 && double.IsFinite(n) ? n : null;
    }

    /// <summary>In a step's settings: the gadgets its session reports to.</summary>
    private void TiedGadgets(FlowNode node)
    {
        var reported = Def.Gadgets.Where(g => g.Reported).ToList();
        if (reported.Count == 0) return;
        Inspector.Children.Add(Heading("Gadgets it updates"));
        var list = new WrapPanel();
        foreach (var g in reported)
        {
            var box = new CheckBox { Content = new TextBlock { Text = g.Name }, IsChecked = g.Takes(node.Id) };
            box.Click += (_, _) =>
            {
                // None listed means every step, so spell them out before one leaves.
                var steps = g.Steps.Count > 0 ? g.Steps.ToList() : Def.Nodes.Where(n => n.IsSession).Select(n => n.Id).ToList();
                steps.Remove(node.Id);
                if (box.IsChecked == true) steps.Add(node.Id);
                if (steps.Count == 0)
                {
                    box.IsChecked = true;
                    _ws.FlowNotice($"{node.Name} is the only step that feeds {g.Name}. Tie it to another step first, or remove the gadget.");
                    return;
                }
                g.Steps = steps;
                Reworded();
            };
            list.Children.Add(box);
        }
        Inspector.Children.Add(list);
    }

    // ------------------------------------------------------------ how it stands

    private void LiveGadget(FlowGadget g, FlowRun? run)
    {
        var points = run?.Gadgets.GetValueOrDefault(g.Id)?.Points ?? [];
        var parts = g.ByStep(Def, run);
        var want = $"gadget{g.Id}{run?.Id}{g.InWords(Def, run)}{points.Count}{string.Join(',', parts)}";
        if (want == _liveDrawn) return;
        _liveDrawn = want;
        Live.Children.Clear();
        if (run is null) return;
        Live.Children.Add(Text(g.InWords(Def, run), 15, Bright, bold: true, wrap: true));
        foreach (var (step, value) in parts)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var number = Text(value.ToString("#,0.##", CultureInfo.CurrentCulture), 11.5, Bright);
            DockPanel.SetDock(number, Dock.Right);
            row.Children.Add(number);
            row.Children.Add(Text(StepName(step), 11.5, Dim, trim: true));
            Live.Children.Add(row);
        }
        if (g.Reported && points.Count > 0)
        {
            Live.Children.Add(Heading("Reports, newest first"));
            foreach (var p in points.AsEnumerable().Reverse().Take(30))
                Live.Children.Add(Text($"{p.At.LocalDateTime:HH:mm}  {StepName(p.Step)}: now {FlowGadget.Format(p.Value)}" + (p.Note.Length > 0 ? $"  ({p.Note})" : ""), 11.5, Dim, margin: new Thickness(0, 2, 0, 0), wrap: true));
        }
        Live.Children.Add(new Border { Height = 1, Background = CardLine, Margin = new Thickness(0, 14, 0, 2) });
    }

    /// <summary>The run waits because a gadget reached its limit.</summary>
    private void NeedsAtLimit(FlowGadget g, FlowRun run)
    {
        bool still = g.Value(Def, run) >= g.Limit;
        NeedsList.Children.Add(Text($"{g.Name} reached its limit", 13, Needs, bold: true));
        NeedsList.Children.Add(Text(still ? "The run is paused: steps that are working finish their pass, and nothing new starts."
            : g.Limit is null ? "Its limit is gone, so the run can go on." : $"The limit is now {FlowGadget.Format(g.Limit ?? 0)}, so the run can go on.",
            12, Bright, margin: new Thickness(0, 3, 0, 0), wrap: true));
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) };
        if (still) Action(buttons, "Change the limit", () => SelectGadget(g.Id), "Go");
        Action(buttons, still ? "Go on without this limit" : "Go on", () => _ws.FlowDo(_host!.Id, e => e.Continue()), still ? "Btn" : "Go",
            still ? "It won't pause this run again, however high the number gets" : null);
        Action(buttons, "Stop the run", () => _ws.FlowStop(_host!.Id));
        NeedsList.Children.Add(buttons);
    }
}
