using Agmen.Hosting;
using Agmen.Memory;

namespace Agmen.Orchestration;

public sealed partial class Orchestrator
{
    private static string WorkingMemoryText(HostedTab caller)
    {
        var notes = WorkingMemory.Notes(caller.Id);
        if (notes.IsEmpty) return "This session has no working memory yet. Agmen writes one after its turns once the user turns it on.";
        return "# Working context\n\n" + (notes.Working.Trim().Length > 0 ? notes.Working.Trim() : "(none yet)")
            + "\n\n# Lessons learned\n\n" + (notes.Lessons.Trim().Length > 0 ? notes.Lessons.Trim() : "(none yet)");
    }
}
