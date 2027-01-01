using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Agmen.Agents;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// Reading usage from a session's transcript. Transcripts grow past 2 GB, so the reader goes
/// through them in chunks: a record split between two chunks still counts, a line too long to
/// be a usage record is skipped, and a partial last line waits for the next read.
/// </summary>
internal static class TranscriptUsageChecks
{
    internal static void Run()
    {
        var path = Path.Combine(AppPaths.DataDir, "transcript-usage.jsonl");
        static string Usage(int output, string model) =>
            $"{{\"type\":\"assistant\",\"message\":{{\"model\":\"{model}\",\"usage\":{{\"input_tokens\":10,\"cache_read_input_tokens\":1000,\"output_tokens\":{output}}}}}}}\n";

        using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
        {
            w.Write(Usage(1, "first"));
            // A huge tool result, longer than any usage record, mentioning "usage" itself.
            w.Write("{\"type\":\"user\",\"usage\":\"" + new string('x', SessionMonitor.LongestUsageLine + 10) + "\"}\n");
            // Padding so the next record straddles the boundary between two chunks.
            w.Flush();
            long length = w.BaseStream.Length;
            long boundary = (length / SessionMonitor.TranscriptChunk + 1) * SessionMonitor.TranscriptChunk;
            w.Write("{\"type\":\"progress\",\"pad\":\"" + new string('p', (int)(boundary - length - 40)) + "\"}\n");
            w.Write(Usage(20, "straddling"));
            w.Write("{\"type\":\"system\",\"note\":\"é — ✓\"}\r\n");
            w.Write(Usage(300, "third").TrimEnd('\n')[..40]);   // still being written
        }

        var state = new SessionMonitor.UsageState();
        SessionMonitor.TailTranscript(path, state);
        Check(state.OutputTokens == 21 && state.Model == "straddling" && state.ContextTokens == 1010,
            $"usage across chunks, past a huge line: output {state.OutputTokens}, model {state.Model}");
        Check(state.Offset < new FileInfo(path).Length, "a partial last line waits");

        File.AppendAllText(path, Usage(300, "third")[40..]);
        SessionMonitor.TailTranscript(path, state);
        Check(state.OutputTokens == 321 && state.Model == "third" && state.Offset == new FileInfo(path).Length,
            $"the rest of the line on the next read: output {state.OutputTokens}");

        SessionMonitor.TailTranscript(path, state);
        Check(state.OutputTokens == 321, "nothing new reads nothing");
        File.Delete(path);

        // Claude Code writes a line for each block of a reply, each with the reply's usage so far.
        static string Block(string id, int output) =>
            $"{{\"message\":{{\"id\":\"{id}\",\"usage\":{{\"input_tokens\":10,\"cache_creation_input_tokens\":5,\"cache_read_input_tokens\":1000,\"output_tokens\":{output}}}}}}}\n";
        File.WriteAllText(path, Block("a", 1) + Block("a", 1) + Block("a", 90) + Block("b", 7));
        var blocks = new SessionMonitor.UsageState();
        SessionMonitor.TailTranscript(path, blocks);
        Check(blocks is { OutputTokens: 97, InputTokens: 30, CachedTokens: 2000 }, $"a reply on several lines counts once: output {blocks.OutputTokens}, input {blocks.InputTokens}");

        // A notice Claude Code writes itself, such as an API error, isn't a reply of the model.
        File.AppendAllText(path, Usage(5, "claude-opus-5-6") + "{\"type\":\"assistant\",\"message\":{\"id\":\"e\",\"model\":\"<synthetic>\",\"usage\":{\"input_tokens\":0,\"output_tokens\":0}}}\n");
        SessionMonitor.TailTranscript(path, blocks);
        Check(blocks is { Model: "claude-opus-5-6", ContextTokens: 1010, OutputTokens: 102 }, $"an API error leaves the model and the context as they were: {blocks.Model}, {blocks.ContextTokens}");
        File.Delete(path);

        Windows();
    }

    /// <summary>
    /// The size Claude Code compacts a conversation at, as its /context showed it on 2.1.358
    /// (2027-01-01) and its documentation gives it for other versions and settings.
    /// </summary>
    private static void Windows()
    {
        static void Window(long wanted, string? model, string? version = "2.1.358", long used = 90_000, string? settings = null, params (string, string)[] environment)
        {
            var json = settings is null ? null : JsonNode.Parse(settings) as JsonObject;
            long got = ClaudeContext.Window(model, version, used, json, name => environment.FirstOrDefault(e => e.Item1 == name).Item2);
            Check(got == wanted, $"the window of {model} on {version} with {used:N0} tokens, {settings} {string.Join(" ", environment)}: {got:N0}, not {wanted:N0}");
        }
        foreach (var model in new[] { "claude-opus-5-6", "claude-opus-5-5", "claude-sonnet-5-6", "claude-haiku-5-5", "claude-fable-5-2", "claude-opus-5", "claude-sonnet-5", "claude-opus-4-7", "us.anthropic.claude-opus-4-8-v1:0" })
            Window(400_000, model);
        Window(400_000, "claude-opus-5-6[1m]");
        Window(200_000, "claude-haiku-4-5-20251001");
        Window(200_000, "claude-opus-4-20250514");
        Window(200_000, "claude-sonnet-4-6");
        Window(1_000_000, "claude-sonnet-4-6[1m]");
        Window(1_000_000, "claude-sonnet-4-6", used: 210_000);
        Window(1_000_000, "claude-opus-5-6", used: 410_000);
        Window(1_000_000, "claude-opus-5-5", "2.1.333");
        Window(1_000_000, "my-gateway-model");
        Window(200_000, "my-gateway-model", "2.1.322");
        Window(200_000, "claude-opus-5-6", environment: ("CLAUDE_CODE_DISABLE_1M_CONTEXT", "1"));
        Window(500_000, "claude-opus-5-6", environment: ("CLAUDE_CODE_AUTO_COMPACT_WINDOW", "500k"));
        Window(600_000, "claude-opus-5-6", settings: """{"env":{"CLAUDE_CODE_AUTO_COMPACT_WINDOW":"600000"},"autoCompactWindow":300000}""");
        Window(300_000, "claude-opus-5-6", settings: """{"autoCompactWindow":300000}""");
        Window(700_000, "claude-opus-5-6", settings: """{"autoCompactWindow":300000,"modelSettings":{"claude-opus-5-6":{"autoCompactWindow":700000}}}""");
        Window(400_000, "claude-opus-5-6", settings: """{"autoCompactWindow":"auto","modelSettings":{"claude-opus-5-6":{"effortLevel":"max"}}}""");
        Window(200_000, "claude-haiku-4-5", settings: """{"autoCompactWindow":700000}""");
        Window(100_000, "claude-opus-5-6", settings: """{"autoCompactWindow":50000}""");
        Window(400_000, "claude-opus-5-6", version: null);
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Transcript usage check failed: {what}.");
    }
}
