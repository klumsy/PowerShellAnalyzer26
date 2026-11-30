using Avalonia;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorGutterMarkerLayoutTests
{
    [Theory]
    [InlineData(13)]
    [InlineData(17)]
    [InlineData(25)]
    public void CombinedMarkersFitDistinctSlotsAndKeepTheirSourceState(double lineHeight)
    {
        var document = new DocumentTabViewModel("layout.ps1", "1\n2\n3\n4\n5");
        document.CurrentExecutionLine = 3;
        document.BreakpointLines.Add(3);
        document.BreakpointLines.Add(4);
        document.TracepointLines = [4];
        document.DisabledBreakpointLines = [4];
        document.BookmarkLines.Add(3);
        document.SetParseFeedback("Error", [new(new ParseIssue("Example", 3, 1, "3", 4, 5))]);

        var markers = EditorGutterMarkers.Capture(document);
        var expanded = markers.ForVisualLine(3, 3);
        Assert.True(expanded.HasExecution);
        Assert.False(expanded.HasFoldedMarkers);
        var glyphs = new EditorGutterGlyph[4];
        Assert.Equal(4, expanded.CopyGlyphs(lineHeight, glyphs));
        Assert.Equal(new[] { EditorGutterMarker.Execution, EditorGutterMarker.Breakpoint,
            EditorGutterMarker.Bookmark, EditorGutterMarker.Diagnostic }, glyphs.Select(glyph => glyph.Marker));
        Assert.All(glyphs, glyph => Assert.False(glyph.IsFolded));
        AssertDisjoint(glyphs, lineHeight);

        var folded = markers.ForVisualLine(1, 5);
        Assert.False(folded.HasExecution);
        Assert.True(folded.HasFoldedMarkers);
        Assert.Equal(4, folded.CopyGlyphs(lineHeight, glyphs));
        Assert.All(glyphs, glyph => Assert.True(glyph.IsFolded));
        AssertDisjoint(glyphs, lineHeight - 2);
        Assert.Contains("Paused at line 3 inside fold", folded.Describe());
        Assert.Contains("disabled tracepoint at line 4 inside fold", folded.Describe());

        var single = markers.ForVisualLine(4, 4);
        Assert.Equal(1, single.CopyGlyphs(lineHeight, glyphs));
        Assert.Equal(11, glyphs[0].Bounds.Width);
        Assert.True(glyphs[0].IsTracepoint);
        Assert.Equal(EditorGutterBreakpointState.Disabled, glyphs[0].BreakpointState);

        static void AssertDisjoint(EditorGutterGlyph[] glyphs, double height)
        {
            var rowBounds = new Rect(0, 0, EditorGutterMarkers.Width, height);
            for (var i = 0; i < glyphs.Length; i++)
            {
                var bounds = glyphs[i].Bounds;
                Assert.True(bounds.Width > 0 && rowBounds.Contains(bounds));
                Assert.All(glyphs.Skip(i + 1), other => Assert.False(bounds.Intersects(other.Bounds)));
            }
        }
    }
}
