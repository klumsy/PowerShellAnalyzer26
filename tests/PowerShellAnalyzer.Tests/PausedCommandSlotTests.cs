using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedCommandSlotTests
{
    private const string Source = """
        function Inspect-Station {
            $row = Read-Probe -StationId:'North' | Select-Object -Property Name; Write-Output Done # keep this
        }
        """;

    [Theory]
    [InlineData("Read-Probe", "Read-Pr", "Read-Pr", false)]
    [InlineData("Read-Probe", "", "", false)]
    [InlineData("-StationId", "-StaOld", "Sta", true)]
    [InlineData("-StationId", "-", "", true)]
    [InlineData("-Property", "-Pr", "Pr", true)]
    [InlineData("Select-Object", "Microsoft.PowerShell.Utility\\", "Microsoft.PowerShell.Utility\\", false)]
    public void MatchesOneLiteralTokenInThePausedStatement(string previous, string replacement, string prefix, bool parameter)
    {
        var start = Source.IndexOf(previous, StringComparison.Ordinal);
        var draft = Source.Remove(start, previous.Length).Insert(start, replacement);
        var caret = start + prefix.Length + (parameter ? 1 : 0);
        var slot = Assert.IsType<PausedCommandSlot>(Capture(draft, caret));
        Assert.Equal((start, replacement.Length, prefix, parameter), (slot.Start, slot.Length, slot.Prefix, slot.IsParameter));
        Assert.Equal(previous is "-Property" or "Select-Object" ? "Select-Object" : "Read-Probe", slot.Context.InvocationName);
        Assert.Equal(parameter ? start : null, slot.Context.CompletionParameterStart);
    }

    [Fact]
    public void AddsOnlyOneParameterBeforeTheFrozenPipelineSuffix()
    {
        var index = Source.IndexOf(" | Select", StringComparison.Ordinal);
        var draft = Source.Insert(index, " -DeTail");
        var slot = Assert.IsType<PausedCommandSlot>(Capture(draft, index + " -De".Length));
        Assert.Equal((index + 1, "-DeTail".Length, "De", true), (slot.Start, slot.Length, slot.Prefix, slot.IsParameter));
        Assert.Equal("Read-Probe", slot.Context.InvocationName);
        Assert.Null(Capture(Source.Insert(index, " -De 42"), index + " -De".Length));
        Assert.Null(Capture(Source.Insert(index, "\n -De"), index + "\n -De".Length));
    }

    [Theory]
    [InlineData(" -Format ", "", "")]
    [InlineData(" -Format:'ShStale'", "'Sh", "Sh")]
    [InlineData(" -Format ShStale", "Sh", "Sh")]
    public void FindsAnAppendedLiteralOrEmptyNamedValueWithoutMovingThePipeline(string insertion, string prefix, string expected)
    {
        var end = Source.IndexOf(" | Select", StringComparison.Ordinal);
        var draft = Source.Insert(end, insertion);
        var start = end + (prefix.Length == 0 ? insertion.Length : insertion.IndexOf(prefix, StringComparison.Ordinal));
        var slot = Assert.IsType<PausedCommandSlot>(Capture(draft, start + prefix.Length));
        Assert.NotNull(slot.Value);
        Assert.Equal(("Read-Probe", start, insertion.Length + end - start, expected),
            (slot.Context.InvocationName, slot.Start, slot.Length, slot.Prefix));
    }

    [Theory]
    [InlineData(" -Format Sh -Extra", "Sh")]
    [InlineData(" -Format Sh <# added comment #>", "Sh")]
    [InlineData(" -Extra; Read-Probe -Format Sh", "Sh")]
    [InlineData(" -Format \"Sh$(Get-Probe)\"", "Sh")]
    public void RejectsAnExtraTokenOrComputedExpressionInAValueOverlay(string insertion, string prefix)
    {
        var end = Source.IndexOf(" | Select", StringComparison.Ordinal);
        var caret = end + insertion.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
        Assert.Null(Capture(Source.Insert(end, insertion), caret));
    }

    [Fact]
    public void RejectsDifferentStatementsAndUnrelatedSourceEdits()
    {
        var nameStart = Source.IndexOf("Read-Probe", StringComparison.Ordinal);
        var later = Source.IndexOf("Write-Output", StringComparison.Ordinal);
        Assert.Null(Capture(Source, later + 5));
        Assert.Null(Capture(Source.Replace("North", "South", StringComparison.Ordinal), nameStart + 4));
        Assert.Null(Capture(Source.Replace("Read-Probe", "& $other", StringComparison.Ordinal), nameStart + 5));
        Assert.Null(Capture(Source, Source.IndexOf("# keep", StringComparison.Ordinal) + 4));

        var saved = "Read-Probe -- -StationId";
        var syntax = PausedEditorMemberSlice.ParseFrozenSource(saved)!;
        Assert.Null(PausedCommandSlot.TryCreateOverlay(syntax, saved, saved[..^6], saved.Length - 6, 1, 1));
    }

    private static PausedCommandSlot? Capture(string draft, int caret) => PausedCommandSlot.TryCreateOverlay(
        PausedEditorMemberSlice.ParseFrozenSource(Source)!, Source, draft, caret, 2, 5);
}
