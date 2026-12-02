using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceReplacementTests
{
    [Fact]
    public void ComposesExactLiteralEditsPreservingLineEndingsAndUpdatingAWholePreviewLine()
    {
        const string original = "FIRST\r\nBeacon beacon\nLast Beacon\r";
        var found = new[] { Hit(original, 2, 8, "Beacon beacon", "beacon"), Hit(original, 3, 6, "Last Beacon", "Beacon"),
            Hit(original, 2, 1, "Beacon beacon", "Beacon") };
        var change = WorkspaceReplacement.Compose(original, found, "$station")!;
        Assert.Equal("FIRST\r\n$station $station\nLast $station\r", change.Updated);
        Assert.Equal(3, change.Edits.Count);
        Assert.Equal(new WorkspaceReplacement.PreviewLine(2, "Beacon beacon", "$station $station"), change.Lines[0]);

        var removed = WorkspaceReplacement.Compose(original, found, "")!;
        Assert.Equal("FIRST\r\n \nLast \r", removed.Updated);
    }

    [Fact]
    public void RejectsSameLineWithNewerSourceAndRejectsOverlaps()
    {
        const string original = "Station\nsecond\n";
        var hit = Hit(original, 1, 1, "Station", "Station");
        Assert.Null(WorkspaceReplacement.Compose("Station\nnewer\n", [hit], "Relay"));
        Assert.Null(WorkspaceReplacement.Compose(original, [hit, hit], "Relay"));
        Assert.Empty(WorkspaceReplacement.Compose(original, [hit], "Station")!.Edits);
        Assert.Null(WorkspaceReplacement.Compose(original, [hit], "a\nb"));
    }

    private static WorkspaceTextMatch Hit(string source, int line, int column, string lineText, string match) =>
        new("file.ps1", "file.ps1", line, column, lineText, "", match, "", false)
        { SourceFingerprint = WorkspaceTextMatch.Fingerprint(source) };
}
