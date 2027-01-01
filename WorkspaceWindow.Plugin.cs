using System.Windows;
using Agmen.Hosting;
using Agmen.Plugins;
using Agmen.Services;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace Agmen;

/// <summary>
/// The workspace's plugin: the roles and skills it gives sessions, and its workflow. The
/// primary runs the workflow with Agmen's tools; the Workflow tab shows where it stands and
/// takes the user's approvals, and a card shows each session's role.
/// </summary>
public partial class WorkspaceWindow
{
    /// <summary>The plugin this workspace runs. A process runs one workspace, so the primary's setup can read it too.</summary>
    internal static WorkspacePlugin? ActivePlugin { get; private set; }

    /// <summary>The workflow's latest run, when it belongs to the plugin the workspace runs now.</summary>
    internal WorkflowRun? Run => _state.Workflow is { } run && ActivePlugin is { } plugin && run.Plugin == plugin.Id ? run : null;

    /// <summary>The workflow changed: a run started or moved on, a session reported, the user approved.</summary>
    internal event Action? WorkflowChanged;

    private bool _workflowShown;
    private HostedTab? _beforeWorkflow;

    /// <summary>Whether the History or Workflow tab is showing in place of a session.</summary>
    private bool PageShown => _historyShown || _workflowShown;

    private void InitPlugin()
    {
        WorkflowPage.Attach(this);
        ActivePlugin = Load(_state.Plugin);
        UpdateWorkflowTab();
    }

    private static WorkspacePlugin? Load(string? id)
    {
        if (id is null) return null;
        var found = PluginCatalog.All().FirstOrDefault(p => p.Id == id);
        if (found?.Plugin is null) Log.Write($"plugin: can't load {id}: {found?.Error ?? "this workspace doesn't have it"}");
        return found?.Plugin;
    }

    /// <summary>Show a session's part in the workflow on its card.</summary>
    internal void ShowRole(HostedTab tab)
    {
        var plugin = ActivePlugin;
        if (plugin is null) tab.RoleLine = "";
        else if (tab.IsPrimary) tab.RoleLine = $"{plugin.Label} · runs the workflow";
        else if (plugin.Role(tab.PluginRole) is { } role)
            tab.RoleLine = role.Label + (role.Skills.Count == 0 ? "" : "  ·  " + string.Join(", ", role.Skills));
        else tab.RoleLine = "";
        if (tab.RoleLine.Length == 0 && Flows.FlowFeature.Enabled) tab.RoleLine = FlowLine(tab);
    }

    /// <summary>Run a plugin in this workspace, or none. Sessions started from now on get its tools; the primary needs a restart for its instructions.</summary>
    internal void SetPlugin(string? id)
    {
        if (id == ActivePlugin?.Id) return;
        if (Run is { } run && !Confirm($"The workflow run '{run.Title}' belongs to {ActivePlugin!.Name}. Switch plugins?\n\nThe run stays saved, and comes back if you switch back.", "Workspace plugin", "Switch"))
            return;
        var plugin = Load(id);
        if (id is not null && plugin is null)
        {
            Notice($"Agmen couldn't load the plugin {id}. agmen.log says why.");
            return;
        }
        ActivePlugin = plugin;
        _state.Plugin = plugin?.Id;
        foreach (var tab in _tabs) ShowRole(tab);
        Log.Write($"plugin: workspace now runs {plugin?.Name ?? "no plugin"}");
        SaveNow();
        WorkflowUpdated();
        if (Primary is { State: TabState.Running or TabState.Starting } primary
            && Confirm($"{(plugin is null ? "The plugin is off" : $"{plugin.Name} is on")}. Restart the primary now, so it {(plugin is null ? "drops" : "learns")} the workflow?\n\n"
                       + "It continues the same conversation. Sessions started from now on get the plugin's tools.", "Workspace plugin", "Restart it", "Not now"))
            RestartTabs([primary]);
    }

    /// <summary>Save the change and show it in the Workflow tab.</summary>
    internal void WorkflowUpdated()
    {
        RequestSave();
        WorkflowChanged?.Invoke();
        UpdateWorkflowTab();
    }

    /// <summary>Whether a tab is open here: a workflow's session whose tab was closed takes no further part.</summary>
    internal bool IsOpen(Guid tabId) => _tabs.Any(t => t.Id == tabId);

    /// <summary>These sessions were closed: a run they took part in goes on without them. Whether that ended a stage, which the primary then hears.</summary>
    private bool LanesClosed(IEnumerable<HostedTab> closed) =>
        ActivePlugin is { } plugin && Run is { } run && closed.Any(t => run.Lanes.Any(l => l.TabId == t.Id)) && Orchestrator.LaneClosed(plugin, run);

    internal void StartRun(WorkflowRun run)
    {
        _state.Workflow = run;
        // The primary has a lane of its own, for the stages it does itself.
        if (Primary is { } primary)
            Workflow.Lane(run, primary.Id, primary.Title, Agmen.Agents.AgentProfiles.Id(primary.Agent), "primary", primary.Cwd);
        WorkflowUpdated();
    }

    /// <summary>The user approved a stage in the Workflow tab, perhaps choosing whose result to take. The primary hears of it at once.</summary>
    internal void ApproveStage(string stageId, string? choice)
    {
        if (ActivePlugin is not { } plugin || Run is not { } run) return;
        try { Workflow.Approve(plugin, run, stageId, choice, DateTimeOffset.Now); }
        catch (PluginError e)
        {
            Notice(e.Message);
            return;
        }
        var stage = plugin.Stage(stageId)!;
        Log.Write($"workflow: the user approved {stage.Id}{(choice is null ? "" : $", choosing {choice}")}");
        WorkflowUpdated();
        TellPrimary($"[Agmen] The user approved the '{stage.Name}' stage in the Workflow tab"
                    + (choice is null ? "." : $" and chose {choice}'s result.") + " Carry on with the workflow.");
    }

    /// <summary>The workflow reached a stage that waits for the user: say so, even when Agmen is behind other windows.</summary>
    internal void AskForApproval(PluginStage stage)
    {
        UpdateWorkflowTab();
        if (!IsActive) Flash();
        if (Notifications)
            RaiseNotify($"{ActivePlugin?.Name}: '{stage.Name}' waits for your approval in the Workflow tab.", null);
    }

    /// <summary>A note from Agmen for the primary, typed in when it is free.</summary>
    internal void TellPrimary(string text, string? key = null)
    {
        if (Primary is not { IsEnded: false } primary) return;
        primary.Enqueue(new OutboxMessage { Text = text, Origin = "agmen", Key = key });
        primary.TryDeliver();
    }

    // ------------------------------------------------------------ the Workflow tab

    private void UpdateWorkflowTab()
    {
        var plugin = ActivePlugin;
        WorkflowTab.Visibility = plugin is null ? Visibility.Collapsed : Visibility.Visible;
        if (plugin is null)
        {
            if (_workflowShown) HideWorkflow();
            return;
        }
        WorkflowTab.Tag = _workflowShown ? "selected" : null;
        WorkflowTabIcon.Text = plugin.Icon.Length > 0 ? plugin.Icon : "▦";
        WorkflowTabTitle.Text = plugin.Name;
        var run = Run;
        WorkflowTabStage.Text = run is null ? "" : plugin.Stage(run.Stage)?.Name ?? "";
        bool waiting = run is not null && Workflow.AwaitsUser(plugin, run, IsOpen);
        WorkflowTabStage.Foreground = waiting ? (System.Windows.Media.Brush)FindResource("AccentBusy") : (System.Windows.Media.Brush)FindResource("TextSecondary");
        WorkflowTab.ToolTip = run is null
            ? $"{plugin.Name}: no run yet. Give the primary work for it."
            : $"{run.Title}: {(waiting ? "waiting for your approval" : $"at {WorkflowTabStage.Text}")}.";
    }

    internal void SelectWorkflow()
    {
        if (ActivePlugin is null) return;
        if (_historyShown) LeaveHistory();
        if (!_workflowShown)
        {
            _workflowShown = true;
            _beforeWorkflow = SelectedTab ?? _beforeHistory;
            TabList.SelectedItem = null;
            WorkflowPage.Visibility = Visibility.Visible;
        }
        WorkflowPage.Reload();
        UpdateWorkflowTab();
        UpdateChrome();
    }

    internal void HideWorkflow()
    {
        if (!_workflowShown) return;
        var back = _beforeWorkflow is { HiddenByCollapse: false } before && _tabs.Contains(before)
            ? before : _tabs.FirstOrDefault(t => !t.HiddenByCollapse);
        LeaveWorkflow();
        if (back is not null) Select(back);
        UpdateChrome();
        FocusSelectedTerminalSoon();
    }

    private void LeaveWorkflow()
    {
        _workflowShown = false;
        _beforeWorkflow = null;
        WorkflowPage.Visibility = Visibility.Collapsed;
        UpdateWorkflowTab();
    }

    /// <summary>A session is selected, or History opens: whichever page shows gives way.</summary>
    private void LeavePages()
    {
        if (_historyShown) LeaveHistory();
        if (_workflowShown) LeaveWorkflow();
    }

    private void OnWorkflowTabClick(object sender, RoutedEventArgs e)
    {
        if (_workflowShown) HideWorkflow();
        else SelectWorkflow();
    }

    /// <summary>
    /// The Workspaces menu's plugin choices: run none, or one of the plugins this workspace has
    /// (Agmen's own and those added here); add one from a folder or a .zip; remove one.
    /// </summary>
    private MenuItem PluginMenu()
    {
        var menu = new MenuItem { Header = "Workspace plugin" };
        var none = new MenuItem { Header = "None", IsChecked = ActivePlugin is null };
        none.Click += (_, _) => SetPlugin(null);
        menu.Items.Add(none);
        var all = PluginCatalog.All();
        foreach (var entry in all)
        {
            var plugin = entry.Plugin;
            var item = plugin is null
                ? new MenuItem { Header = entry.Id.Replace("_", "__") + " (can't load)", IsEnabled = false, ToolTip = entry.Error }
                : new MenuItem
                {
                    Header = plugin.Label.Replace("_", "__"), IsChecked = plugin.Id == ActivePlugin?.Id,
                    ToolTip = $"{plugin.Description}\n\n{plugin.Version} · {SourceText(entry)}".Trim(),
                };
            if (plugin is not null) item.Click += (_, _) => SetPlugin(plugin.Id);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var folder = new MenuItem { Header = "Add a plugin from a folder…", ToolTip = "Use a plugin where it is: right for a plugin you're writing. Only this workspace sees it." };
        folder.Click += (_, _) => AddPluginFolder();
        menu.Items.Add(folder);
        var zip = new MenuItem { Header = "Install a plugin from a .zip…", ToolTip = "Copy a plugin into this workspace. Only this workspace sees it." };
        zip.Click += (_, _) => InstallPluginZip();
        menu.Items.Add(zip);
        var removable = all.Where(e => e.Removable).ToList();
        var remove = new MenuItem { Header = "Remove a plugin", IsEnabled = removable.Count > 0 };
        foreach (var entry in removable)
        {
            var item = new MenuItem { Header = (entry.Plugin?.Label ?? entry.Id).Replace("_", "__"), ToolTip = SourceText(entry) };
            item.Click += (_, _) => RemovePlugin(entry);
            remove.Items.Add(item);
        }
        menu.Items.Add(remove);
        return menu;
    }

    private static string SourceText(PluginCatalog.Entry entry) => entry.From switch
    {
        PluginCatalog.Source.BuiltIn => "Comes with Agmen",
        PluginCatalog.Source.Copy => $"Installed in this workspace: {entry.Folder}",
        _ => $"Used in place from {entry.Folder}",
    };

    private void AddPluginFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Choose the plugin's folder: the one with agmen-plugin.json in it.",
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        try { Offer(PluginCatalog.AddInPlace(dialog.SelectedPath)); }
        catch (Exception e) when (e is PluginError or System.IO.IOException or UnauthorizedAccessException)
        {
            Notice($"Agmen can't use that plugin. {e.Message}");
        }
    }

    private void InstallPluginZip()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Agmen plugin (*.zip)|*.zip", Title = "Install a plugin in this workspace" };
        if (dialog.ShowDialog(this) != true) return;
        try { Offer(PluginCatalog.InstallZip(dialog.FileName)); }
        catch (Exception e) when (e is PluginError or System.IO.IOException or UnauthorizedAccessException)
        {
            Notice($"Agmen can't install that plugin. {e.Message}");
        }
    }

    /// <summary>A plugin was added: run it now, if the user wants.</summary>
    private void Offer(WorkspacePlugin plugin)
    {
        if (plugin.Id == ActivePlugin?.Id)
        {
            // The same plugin again: pick up its changes.
            ActivePlugin = plugin;
            foreach (var tab in _tabs) ShowRole(tab);
            WorkflowUpdated();
            Notice($"{plugin.Name} {plugin.Version} is updated. Restart the primary to give it the new instructions.");
            return;
        }
        if (Confirm($"{plugin.Name} {plugin.Version} is added to this workspace. Run it now?", "Workspace plugin", "Run it", "Not now"))
            SetPlugin(plugin.Id);
    }

    private void RemovePlugin(PluginCatalog.Entry entry)
    {
        var name = entry.Plugin?.Name ?? entry.Id;
        var what = entry.From == PluginCatalog.Source.Copy
            ? "Its copy in this workspace goes to the Recycle Bin."
            : $"Its folder stays where it is ({entry.Folder}).";
        if (!Confirm($"Remove {name} from this workspace?\n\n{what}", "Workspace plugin", "Remove")) return;
        if (entry.Plugin?.Id == ActivePlugin?.Id) SetPlugin(null);
        if (ActivePlugin is not null && entry.Plugin?.Id == ActivePlugin.Id) return;   // the user kept it running
        try { PluginCatalog.Remove(entry); }
        catch (Exception e) when (e is PluginError or System.IO.IOException or UnauthorizedAccessException)
        {
            Notice($"Agmen couldn't remove {name}. {e.Message}");
        }
    }
}
