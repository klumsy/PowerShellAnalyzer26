using Avalonia;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

[Flags]
internal enum EditorGutterMarker
{
    None = 0,
    Execution = 1,
    Breakpoint = 2,
    Bookmark = 4,
    Diagnostic = 8
}

internal enum EditorGutterBreakpointState
{
    Enabled,
    Disabled,
    Pending
}

internal readonly record struct EditorGutterLine(int Number, EditorGutterMarker Markers,
    bool IsTracepoint = false, EditorGutterBreakpointState BreakpointState = EditorGutterBreakpointState.Enabled,
    bool HasMixedBreakpoints = false);

internal readonly record struct EditorGutterGlyph(EditorGutterMarker Marker, Rect Bounds, bool IsFolded,
    bool IsTracepoint, EditorGutterBreakpointState BreakpointState, bool HasMixedBreakpoints = false);

internal sealed class EditorGutterMarkers
{
    public const double Width = 14;
    private static readonly EditorGutterMarker[] MarkerOrder =
        [EditorGutterMarker.Execution, EditorGutterMarker.Breakpoint, EditorGutterMarker.Bookmark, EditorGutterMarker.Diagnostic];

    private readonly EditorGutterLine[] _lines;

    private EditorGutterMarkers(EditorGutterLine[] lines) => _lines = lines;

    public static EditorGutterMarkers Capture(DocumentTabViewModel? document)
    {
        if (document is null)
        {
            return new([]);
        }

        var byLine = new Dictionary<int, EditorGutterLine>();
        var tracepoints = document.TracepointLines.ToHashSet();
        var mixed = document.MixedBreakpointLines.ToHashSet();
        var disabled = document.DisabledBreakpointLines.ToHashSet();
        var pending = document.PendingBreakpointLines.ToHashSet();
        foreach (var number in document.BreakpointLines)
        {
            byLine[number] = new(number, EditorGutterMarker.Breakpoint, tracepoints.Contains(number),
                pending.Contains(number) ? EditorGutterBreakpointState.Pending :
                disabled.Contains(number) ? EditorGutterBreakpointState.Disabled : EditorGutterBreakpointState.Enabled, mixed.Contains(number));
        }

        foreach (var number in document.BookmarkLines)
        {
            Add(number, EditorGutterMarker.Bookmark);
        }
        foreach (var issue in document.ParseIssues)
        {
            Add(issue.Line, EditorGutterMarker.Diagnostic);
        }
        if (document.CurrentExecutionLine is > 0 and var current)
        {
            Add(current, EditorGutterMarker.Execution);
        }

        return new(byLine.Values.OrderBy(line => line.Number).ToArray());

        void Add(int number, EditorGutterMarker marker)
        {
            var line = byLine.TryGetValue(number, out var existing) ? existing : new EditorGutterLine(number, EditorGutterMarker.None);
            byLine[number] = line with { Markers = line.Markers | marker };
        }
    }

    public Row ForVisualLine(int first, int last)
    {
        var low = 0;
        var high = _lines.Length;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (_lines[mid].Number < first)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return new(_lines, low, first, last);
    }

    internal readonly struct Row(EditorGutterLine[] lines, int start, int first, int last)
    {
        public bool HasExecution => start < lines.Length && lines[start].Number == first &&
            (lines[start].Markers & EditorGutterMarker.Execution) != 0;

        public bool HasFoldedMarkers
        {
            get
            {
                var index = start < lines.Length && lines[start].Number == first ? start + 1 : start;
                return index < lines.Length && lines[index].Number <= last;
            }
        }

        public int CopyGlyphs(double rowHeight, Span<EditorGutterGlyph> glyphs)
        {
            var visible = EditorGutterMarker.None;
            var all = EditorGutterMarker.None;
            EditorGutterLine breakpoint = default;
            for (var i = start; i < lines.Length && lines[i].Number <= last; i++)
            {
                var line = lines[i];
                if (line.Number == first)
                {
                    visible = line.Markers;
                }
                if ((line.Markers & EditorGutterMarker.Breakpoint) != 0 &&
                    ((all & EditorGutterMarker.Breakpoint) == 0 || (breakpoint.IsTracepoint && !line.IsTracepoint && breakpoint.Number != first)))
                {
                    breakpoint = line;
                }
                all |= line.Markers;
            }

            var count = 0;
            foreach (var marker in MarkerOrder)
            {
                if ((all & marker) != 0)
                {
                    glyphs[count++] = new(marker, default, (visible & marker) == 0, breakpoint.IsTracepoint, breakpoint.BreakpointState,
                        breakpoint.HasMixedBreakpoints);
                }
            }
            if (count == 0)
            {
                return 0;
            }

            var height = Math.Max(0, rowHeight - (HasFoldedMarkers ? 3 : 1));
            var columns = Math.Min(count, 2);
            var rows = (count + columns - 1) / columns;
            const double gap = 1.5;
            var cell = Width / columns;
            var width = Math.Min(count == 1 ? 11 : 5.5, Math.Max(0, (height - (rows - 1) * gap) / rows));
            var top = (height - rows * width - (rows - 1) * gap) / 2;
            for (var i = 0; i < count; i++)
            {
                glyphs[i] = glyphs[i] with
                {
                    Bounds = new((i % columns + 0.5) * cell - width / 2, top + i / columns * (width + gap), width, width)
                };
            }
            return count;
        }

        public string? Describe()
        {
            if (start >= lines.Length || lines[start].Number > last)
            {
                return null;
            }

            const int maxSourceLines = 5;
            var labels = new List<string>();
            var count = 0;
            for (var i = start; i < lines.Length && lines[i].Number <= last; i++)
            {
                var line = lines[i];
                if (++count > maxSourceLines)
                {
                    continue;
                }
                var state = line.BreakpointState switch
                {
                    EditorGutterBreakpointState.Disabled => "disabled ",
                    EditorGutterBreakpointState.Pending => "pending ",
                    _ => string.Empty
                };
                var location = $"at line {line.Number}" + (line.Number == first ? string.Empty : " inside fold");
                if ((line.Markers & EditorGutterMarker.Execution) != 0) labels.Add($"Paused {location}");
                if ((line.Markers & EditorGutterMarker.Breakpoint) != 0)
                {
                    var kind = line.HasMixedBreakpoints ? "breakpoint and tracepoint" : line.IsTracepoint ? "tracepoint" : "breakpoint";
                    labels.Add($"{state}{kind} {location}");
                }
                if ((line.Markers & EditorGutterMarker.Bookmark) != 0) labels.Add($"bookmark {location}");
                if ((line.Markers & EditorGutterMarker.Diagnostic) != 0) labels.Add($"diagnostic {location}");
            }

            if (count > maxSourceLines)
            {
                labels.Add($"{count - maxSourceLines} more marked lines inside fold");
            }
            return labels.Count == 0 ? null : string.Join("; ", labels);
        }
    }
}
