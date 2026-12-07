using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Agmen.Hosting;
using Agmen.Models;
using Agmen.Services;

namespace Agmen.Tests;

/// <summary>
/// The files a session sent to the user: read from its transcript as it grows, hidden until
/// another one is sent, and previewed without keeping the file open.
/// </summary>
internal static class SentFileChecks
{
    internal static void Run()
    {
        Reading();
        Hiding();
        Previews();
    }

    private static void Reading()
    {
        var path = Path.Combine(AppPaths.DataDir, "sent-files.jsonl");
        var state = new SessionMonitor.UsageState();
        void Append(string text)
        {
            File.AppendAllText(path, text, new UTF8Encoding(false));
            SessionMonitor.TailTranscript(path, state);
        }
        string[] Names() => state.Sent.Files.Select(f => f.Name).ToArray();

        Append(Call("t1", "SendUserFile"));
        // A copy of the result in a request to Claude's API, without the files: it must not stand in for the result.
        Append(JsonSerializer.Serialize(new
        {
            type = "api-request-blob", message = new { role = "user", content = new[] { new { type = "tool_result", tool_use_id = "t1" } } },
        }) + "\n");
        Check(Names().Length == 0, "a call without its result yet");
        var result = Result("t1", 1, "Two stills", (@"C:\work\a one.png", 2048), (@"C:\work\b.md", 10));
        Append(result[..60]);
        Check(Names().Length == 0, "a result still being written");
        Append(result[60..]);
        Check(Names() is ["a one.png", "b.md"] && state.Sent.Files[0] is { Caption: "Two stills", Size: 2048, SentAt: not null }, "two files sent at once");

        Append(Call("t2", "Bash") + Result("t2", 2, "", (@"C:\work\not-sent.png", 1)));
        Append(Call("t3", "SendUserFile") + Result("t3", 3, "", error: true, (@"C:\work\failed.png", 1)));
        Append(JsonSerializer.Serialize(new { type = "user", message = new { content = "the words \"SendUserFile\" and \"tool_result\"" } }) + "\n");
        Append("{\"type\":\"assistant\",\"message\":{\"content\":[{\"name\":\"SendUserFile\",\n");
        Check(Names() is ["a one.png", "b.md"], "another tool's result, a failed send, a mention and a damaged line");

        Append(Call("t4", "SendUserFile") + Result("t4", 4, "", (@"\\server\share\x.png", 1), ("//server/share/y.png", 1), ("relative.png", 1), (@"C:\work\", 1)));
        Check(Names() is ["a one.png", "b.md"], "a network share, a relative path and a folder");

        Append(Call("t5", "SendUserMessage") + Result("t5", 5, "Again", (@"c:\work\A ONE.png", 4096)));
        Check(Names() is ["b.md", "A ONE.png"] && state.Sent.Files[1] is { Caption: "Again", Size: 4096 }, "a file sent again");

        for (int i = 0; i < SentFileReader.Most + 5; i++) Append(Call("m" + i, "SendUserFile") + Result("m" + i, 6, "", ($@"C:\work\{i}.png", 1)));
        Check(Names().Length == SentFileReader.Most && Names()[^1] == $"{SentFileReader.Most + 4}.png", "only the newest are kept");

        File.Delete(path);
        Append(Call("t9", "SendUserFile") + Result("t9", 9, "", (@"C:\work\new.png", 1)));
        Check(Names() is ["new.png"], "a transcript that was replaced");
        File.Delete(path);
    }

    private static void Hiding()
    {
        var tab = new HostedTab(AppPaths.DataDir, null);
        var first = new SentFile(@"C:\work\a.png", "", 1, DateTimeOffset.Now.AddMinutes(-5));
        var second = new SentFile(@"C:\work\b.png", "", 1, DateTimeOffset.Now);
        tab.UpdateFrom(new SessionInfo { SentFiles = [first] });
        Check(!tab.FilesHidden, "files show at first");
        tab.HideFiles(true);
        Check(tab.FilesHidden, "hidden files");
        var saved = JsonSerializer.Deserialize<SavedTab>(JsonSerializer.Serialize(
            new SavedTab(tab.Id, tab.Cwd, null, null, false, FilesHiddenUpTo: tab.FilesHiddenUpTo)))!;
        tab.FilesHiddenUpTo = saved.FilesHiddenUpTo;
        Check(tab.FilesHidden, "files stay hidden through a restart");
        tab.UpdateFrom(new SessionInfo { SentFiles = [first, second] });
        Check(!tab.FilesHidden, "a new file shows them again");
        tab.HideFiles(true);
        tab.HideFiles(false);
        Check(!tab.FilesHidden, "shown again by the user");
    }

    private static void Previews()
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDir, "previews")).FullName;
        string Picture(string name, int width, int height)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, new byte[width * 3 * height], width * 3)));
            var file = Path.Combine(folder, name);
            using var stream = File.Create(file);
            encoder.Save(stream);
            return file;
        }
        (int, int)? Size(string file) => FilePreview.Load(file, 80, 50).Picture is { IsFrozen: true } p ? (p.PixelWidth, p.PixelHeight) : null;

        var wide = Picture("wide one.png", 1600, 400);
        Check(Size(wide) is (200, 50), $"a wide picture covers the card: {Size(wide)}");
        Check(Size(Picture("tall.png", 400, 1600)) is (80, 320), "a tall picture covers the card");
        Check(Size(Picture("small.png", 20, 10)) is (20, 10), "a small picture isn't enlarged");
        File.Delete(wide);
        Check(FilePreview.Load(wide, 80, 50) is { Exists: false, Picture: null }, "a deleted file, which the preview hadn't kept open");
        var broken = Path.Combine(folder, "broken.png");
        File.WriteAllText(broken, "not a picture");
        Check(FilePreview.Load(broken, 80, 50) is { Exists: true, Picture: null }, "a damaged picture");
        var text = Path.Combine(folder, "notes.md");
        File.WriteAllText(text, "notes");
        Check(FilePreview.Load(text, 80, 50) is { Exists: true, Picture: null }, "a file that isn't a picture");
    }

    private static string Call(string id, string tool) => JsonSerializer.Serialize(new
    {
        type = "assistant", message = new { role = "assistant", content = new[] { new { type = "tool_use", id, name = tool, input = new { } } } },
    }) + "\n";

    private static string Result(string id, int minute, string caption, params (string Path, long Size)[] files) => Result(id, minute, caption, false, files);

    private static string Result(string id, int minute, string caption, bool error, params (string Path, long Size)[] files) => JsonSerializer.Serialize(new
    {
        type = "user", timestamp = $"2026-12-07T16:{minute:00}:00.000Z",
        message = new { role = "user", content = new[] { new { type = "tool_result", tool_use_id = id, content = "sent", is_error = error } } },
        toolUseResult = new { caption, attachments = files.Select(f => new { path = f.Path, size = f.Size }) },
    }) + "\n";

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception($"Sent files check failed: {what}.");
    }
}
