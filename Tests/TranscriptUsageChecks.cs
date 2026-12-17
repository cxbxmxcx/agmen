using System.IO;
using System.Text;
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
        File.Delete(path);
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Transcript usage check failed: {what}.");
    }
}
