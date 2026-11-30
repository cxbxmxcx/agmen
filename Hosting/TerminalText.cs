using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Point = System.Windows.Point;

namespace Agmen.Hosting;

/// <summary>
/// Reads a tab's terminal the way a screen reader does, through UI Automation: the terminal
/// control serves its whole buffer there, scrollback included, and maps a point on the screen to
/// the text under it. Call it off the UI thread: the terminal answers on that thread.
/// </summary>
internal static class TerminalText
{
    /// <summary>At most this many rows on each side of the one clicked are joined, for a link the terminal wrapped.</summary>
    private const int MaxWrappedRows = 8;

    /// <summary>
    /// The row under a point on the screen, joined with the rows the terminal wrapped it from and
    /// onto, and the column the point falls in. Null when there's no terminal text there.
    /// </summary>
    internal static (string Text, int Column)? At(IntPtr terminal, Point screen, int columns)
    {
        try
        {
            var element = AutomationElement.FromHandle(terminal);
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
            var text = (TextPattern)pattern;
            var hit = text.RangeFromPoint(screen);
            var row = hit.Clone();
            row.ExpandToEnclosingUnit(TextUnit.Line);
            var before = row.Clone();
            before.MoveEndpointByRange(TextPatternRangeEndpoint.End, hit, TextPatternRangeEndpoint.Start);
            int column = before.GetText(-1).Length;
            var line = Row(row);

            // A row the terminal filled to its last column goes on in the next row.
            var up = row.Clone();
            for (int i = 0; i < MaxWrappedRows && up.Move(TextUnit.Line, -1) != 0; i++)
            {
                up.ExpandToEnclosingUnit(TextUnit.Line);
                var previous = Row(up);
                if (!Full(previous, columns)) break;
                line = previous + line;
                column += previous.Length;
            }
            var last = Row(row);
            var down = row.Clone();
            for (int i = 0; i < MaxWrappedRows && Full(last, columns) && down.Move(TextUnit.Line, 1) != 0; i++)
            {
                down.ExpandToEnclosingUnit(TextUnit.Line);
                last = Row(down);
                line += last;
            }
            return (line, column);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException
                                       or COMException or TimeoutException)
        {
            Services.Log.Write($"link: couldn't read the terminal's text: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The last rows of the terminal's buffer, blank rows below the last text left out, or null
    /// when the terminal can't be read.
    /// </summary>
    internal static string[]? LastRows(IntPtr terminal, int count)
    {
        try
        {
            var element = AutomationElement.FromHandle(terminal);
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
            var range = ((TextPattern)pattern).DocumentRange.Clone();
            range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Line, -count);
            var rows = range.GetText(-1).Replace("\r\n", "\n").Split('\n');
            int end = rows.Length;
            while (end > 0 && string.IsNullOrWhiteSpace(rows[end - 1])) end--;
            return rows[..end];
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException
                                       or COMException or TimeoutException)
        {
            return null;
        }
    }

    private static string Row(TextPatternRange range) => range.GetText(-1).TrimEnd('\r', '\n');

    private static bool Full(string row, int columns) => columns > 0 && row.Length >= columns && row[^1] != ' ';
}
