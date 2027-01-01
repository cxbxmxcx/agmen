using System.IO;
using Agmen.Agents;
using Agmen.Memory;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>Working memory: what the observer reads, how its answer is read, and where the notes go.</summary>
internal static class MemoryChecks
{
    internal static void Run()
    {
        // Only what it hasn't read, and of a long stretch the start and the latest.
        Expect(WorkingMemory.Unread("abcdef", 4) == "ef" && WorkingMemory.Unread("abc", 9) == "abc", "the unread part is wrong");
        var longText = new string('a', WorkingMemory.HeadRead) + new string('m', 200_000) + new string('z', WorkingMemory.MostRead - WorkingMemory.HeadRead);
        var cut = WorkingMemory.Unread(longText, 0);
        Expect(cut.StartsWith(new string('a', WorkingMemory.HeadRead)) && cut.EndsWith(new string('z', WorkingMemory.MostRead - WorkingMemory.HeadRead))
               && !cut.Contains('m') && cut.Contains("left out"), "a long stretch must keep its start and its end");

        // Claude's answer: the structured output, or JSON inside the text.
        var structured = WorkingMemory.Parse("""{"type":"result","result":"","structured_output":{"working":"## Goal\nship it","lessons":"- test first"}}""");
        Expect(structured is { Working: "## Goal\nship it", Lessons: "- test first" }, "the structured answer wasn't read");
        var inText = WorkingMemory.Parse("""{"type":"result","result":"Here: {\"working\":\"w\",\"lessons\":\"\"} done"}""");
        Expect(inText is { Working: "w", Lessons: "" }, "an answer in the text wasn't read");
        Expect(WorkingMemory.Parse("not json") is null && WorkingMemory.Parse("""{"result":"no notes"}""") is null, "a non-answer was taken for notes");

        // Notes and state are the session's own, and go with it to another workspace.
        var tab = Guid.NewGuid();
        Expect(WorkingMemory.Notes(tab).IsEmpty && !WorkingMemory.Exists(tab), "a new session has notes");
        WorkingMemory.Save(tab, new MemoryNotes("## Goal\nx", "- y"));
        WorkingMemory.Save(tab, new MemoryState { On = true, Budget = 80_000, Read = 12 });
        var state = WorkingMemory.State(tab);
        Expect(state is { On: true, Budget: 80_000, Read: 12 } && WorkingMemory.Notes(tab).Working.Trim() == "## Goal\nx", "notes or state were lost");
        var other = Path.Combine(AppPaths.DataDir, "memory-check");
        var copy = Guid.NewGuid();
        WorkingMemory.CopyTo(tab, copy, other);
        Expect(File.ReadAllText(Path.Combine(other, "memory", copy.ToString("N"), "lessons.md")).Trim() == "- y", "memory didn't go along");

        // The budget counts the conversation, not the instructions and tools every session carries.
        var measured = new MemoryState { Fixed = WorkingMemory.FixedPart(104_000, 8_000) };
        Expect(measured.Fixed == 102_000 && WorkingMemory.Used(150_000, measured) == 48_000 && WorkingMemory.Used(90_000, measured) == 0
               && WorkingMemory.FixedPart(1_000, 400_000) == 0, "the budget must leave out the fixed part");

        // Lessons go under their own heading, after what the file says.
        var folder = Path.Combine(AppPaths.DataDir, "lessons-check");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "AGENTS.md"), "# Rules\nBe brief.");
        var file = WorkingMemory.AddLessonsTo(folder, AgentKind.Codex, "- never touch tests");
        var text = File.ReadAllText(file);
        Expect(Path.GetFileName(file) == "AGENTS.md" && text.StartsWith("# Rules\nBe brief.\n\n## Lessons learned (") && text.EndsWith("- never touch tests\n"),
            "lessons weren't added under their heading");
        Expect(WorkingMemory.InstructionsFile(AgentKind.Claude) == "CLAUDE.md", "Claude reads CLAUDE.md");
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
