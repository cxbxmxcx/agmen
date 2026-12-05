using System.Windows;
using System.Windows.Controls;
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
        var found = PluginCatalog.All().FirstOrDefault(p => p.Plugin?.Id == id || p.Plugin is null && System.IO.Path.GetFileName(p.Folder) == id);
        if (found.Plugin is null) Log.Write($"plugin: can't load {id}: {found.Error ?? "not found"}");
        return found.Plugin;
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
    }

    /// <summary>Run a plugin in this workspace, or none. Sessions started from now on get its tools; the primary needs a restart for its instructions.</summary>
    internal void SetPlugin(string? id)
    {
        if (id == ActivePlugin?.Id) return;
        if (Run is { } run && !Confirm($"The workflow run '{run.Title}' belongs to {ActivePlugin!.Name}. Switch plugins? The run stays saved, and comes back if you switch back.", "Workspace plugin"))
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
            && Confirm($"{(plugin is null ? "The plugin is off" : $"{plugin.Name} is on")}. Restart the primary now, so it {(plugin is null ? "drops" : "learns")} the workflow? "
                       + "It continues the same conversation. Sessions started from now on get the plugin's tools.", "Workspace plugin"))
            RestartTabs([primary]);
    }

    /// <summary>Save the change and show it in the Workflow tab.</summary>
    internal void WorkflowUpdated()
    {
        RequestSave();
        WorkflowChanged?.Invoke();
        UpdateWorkflowTab();
    }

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
        bool waiting = run is not null && plugin.Stage(run.Stage) is { Approval: true } current && !run.Approvals.ContainsKey(current.Id);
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

    /// <summary>The Workspaces menu's plugin choices: none, or any plugin Agmen found.</summary>
    private MenuItem PluginMenu()
    {
        var menu = new MenuItem { Header = "Workspace plugin" };
        var none = new MenuItem { Header = "None", IsChecked = ActivePlugin is null };
        none.Click += (_, _) => SetPlugin(null);
        menu.Items.Add(none);
        foreach (var (folder, plugin, error) in PluginCatalog.All())
        {
            var item = plugin is null
                ? new MenuItem { Header = System.IO.Path.GetFileName(folder) + " (can't load)", IsEnabled = false, ToolTip = error }
                : new MenuItem { Header = plugin.Label.Replace("_", "__"), IsChecked = plugin.Id == ActivePlugin?.Id, ToolTip = plugin.Description };
            if (plugin is not null) item.Click += (_, _) => SetPlugin(plugin.Id);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var open = new MenuItem { Header = "Open plugins folder" };
        open.Click += (_, _) =>
        {
            System.IO.Directory.CreateDirectory(PluginCatalog.UserFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PluginCatalog.UserFolder) { UseShellExecute = true });
        };
        menu.Items.Add(open);
        return menu;
    }
}
