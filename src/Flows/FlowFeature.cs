namespace Agmen.Flows;

/// <summary>
/// Workflows are put away for now: their tab, their tools and their template are hidden unless
/// AGMEN_WORKFLOWS=1 is set. The code stays, and workflows saved earlier stay as they are.
/// </summary>
public static class FlowFeature
{
    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("AGMEN_WORKFLOWS") == "1";

    /// <summary>The tools that make, run or take part in a workflow.</summary>
    public static readonly HashSet<string> Tools = new(StringComparer.Ordinal)
    {
        "get_workflow", "set_workflow", "run_workflow", "update_gadget", "get_node_task", "finish_node", "ask_node",
    };
}
