using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedEditorMemberOverlayTests
{
    [Theory]
    [InlineData("$value.A", "$value.Len^gth", "Length", 1, 1)]
    [InlineData("$value.Name", "$value.Length^", "Length", 1, 1)]
    [InlineData("$value.Name", "$value.^Size", "Size", 1, 1)]
    [InlineData("$value.Length", "$value.L^", "L", 1, 1)]
    [InlineData("$value.Length", "$value.^", "", 1, 1)]
    [InlineData("$value.Substring(1)", "$value.^(1)", "", 1, 1)]
    [InlineData("$value.Name # keep", "$value.N^ame # keep", "Name", 1, 1)]
    [InlineData("function Test-Example {\r\n\t$result = $value.Name # keep\r\n}",
        "function Test-Example {\r\n\t$result = $value.Le^ngth # keep\r\n}", "Length", 2, 2)]
    [InlineData("$result =\n  $value.Substring(1); Write-Output 'keep'",
        "$result =\n  $value.Sub^(1); Write-Output 'keep'", "Sub", 1, 1)]
    [InlineData("Write-Output 'first'; $value.Name", "Write-Output 'first'; $value.Le^ngth", "Length", 1, 23)]
    public void ProjectsTheDraftMemberAndUnchangedReceiver(string frozen, string markedDraft, string member, int line, int column)
    {
        var caret = markedDraft.IndexOf('^');
        var draft = markedDraft.Remove(caret, 1);

        var slice = Assert.IsType<PausedEditorMemberSlice>(PausedEditorMemberSlice.TryCreateOverlay(frozen, draft, caret, line, column));

        Assert.Equal("value", slice.ReceiverName);
        Assert.Equal(draft.IndexOf("$value", StringComparison.Ordinal), slice.ReceiverStart);
        Assert.Equal(slice.ReceiverStart + "$value.".Length, slice.MemberStart);
        Assert.Equal(slice.MemberStart + member.Length, slice.MemberEnd);
        Assert.Equal(member, draft[slice.MemberStart..slice.MemberEnd]);
    }

    [Theory]
    [InlineData("Write-Output $first.Le^ngth $second.Name", "first")]
    [InlineData("Write-Output $first.Name $second.Le^ngth", "second")]
    public void SelectsTheOnlyMatchingSlotInAStatement(string markedDraft, string receiver)
    {
        const string frozen = "Write-Output $first.Name $second.Name";
        var caret = markedDraft.IndexOf('^');
        var draft = markedDraft.Remove(caret, 1);

        var slice = Assert.IsType<PausedEditorMemberSlice>(PausedEditorMemberSlice.TryCreateOverlay(frozen, draft, caret, 1, 1));

        Assert.Equal(receiver, slice.ReceiverName);
        Assert.Equal($"${receiver}.Length", draft[slice.ReceiverStart..slice.MemberEnd]);
    }

    [Theory]
    [InlineData("$value.Name", "$Value.Len^gth", 1, 1)]
    [InlineData("$value.Name", "$other.Len^gth", 1, 1)]
    [InlineData("$value.Name", "$value .Len^gth", 1, 1)]
    [InlineData("${value}?.Name", "${value}.Len^gth", 1, 1)]
    [InlineData("${value}?.Name", "${other}?.Len^gth", 1, 1)]
    [InlineData("$local:value.Name", "$other.Len^gth", 1, 1)]
    [InlineData("$value.Name # keep", "$value.Len^gth # Keep", 1, 1)]
    [InlineData("# keep\r\n$value.Name", "# keep\n$value.Len^gth", 2, 1)]
    [InlineData("$value.Substring(1)", "$value.Sub^(2)", 1, 1)]
    [InlineData("Write-Output $first.Name $second.Name", "Write-Output $first.Len^gth $second.Size", 1, 1)]
    [InlineData("$value.Name; Write-Output 'keep'", "$value.L^", 1, 1)]
    [InlineData("$value.Name", "$value.N^ame; Write-Output 'extra'", 1, 1)]
    [InlineData("$value.Name", "$value.N^ame\nWrite-Output 'extra'", 1, 1)]
    [InlineData("$value.Name", "$value.N^ame|Write-Output", 1, 1)]
    [InlineData("$value.Name", "$value.N^ame$(Write-Output 'extra')", 1, 1)]
    [InlineData("$value.Name", "$value.N^ame`", 1, 1)]
    [InlineData("$value.Name", "$value.'N^ame'", 1, 1)]
    [InlineData("$value.Name", "$value.^ ", 1, 1)]
    [InlineData("$value.Name", "$value.N^ame.More", 1, 1)]
    [InlineData("$value.Name", "$value^.Length", 1, 1)]
    [InlineData("$value.Name # keep", "$value.Length ^# keep", 1, 1)]
    [InlineData("Write-Output $first.Name $second.Name", "Write-Output $first.Na^me $second.Length", 1, 1)]
    [InlineData("$first.Name\n$value.Name", "$first.Name\n$value.Len^gth", 1, 1)]
    [InlineData("Write-Output 'first'; $value.Name", "Write-Output 'first'; $value.Len^gth", 1, 1)]
    [InlineData("  $value.Name", "  $value.Len^gth", 1, 1)]
    [InlineData("$result = $value.Name", "$result = $value.Len^gth", 1, 11)]
    [InlineData("'first' | Write-Output $value.Name", "'first' | Write-Output $value.Len^gth", 1, 1)]
    [InlineData("$value.Name.More", "$value.Len^gth.More", 1, 1)]
    [InlineData("$value.Name = 1", "$value.Len^gth = 1", 1, 1)]
    [InlineData("$global:value.Name", "$global:value.Len^gth", 1, 1)]
    [InlineData("$value.'Name'", "$value.Len^gth", 1, 1)]
    [InlineData("$value.", "$value.Len^gth", 1, 1)]
    [InlineData("$value.Name\n{", "$value.Len^gth\n{", 1, 1)]
    [InlineData("using module 'PausedEditorNoDiscovery'\n$value.Name", "using module 'PausedEditorNoDiscovery'\n$value.Len^gth", 2, 1)]
    [InlineData("using assembly 'PausedEditorNoDiscovery'\n$value.Name", "using assembly 'PausedEditorNoDiscovery'\n$value.Len^gth", 2, 1)]
    [InlineData("#requires -Modules PausedEditorNoDiscovery\n$value.Name", "#requires -Modules PausedEditorNoDiscovery\n$value.Len^gth", 2, 1)]
    public void RejectsAnUnprovedOverlay(string frozen, string markedDraft, int line, int column)
    {
        var caret = markedDraft.IndexOf('^');

        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay(frozen, markedDraft.Remove(caret, 1), caret, line, column));
    }

    [Theory]
    [InlineData(-1, 1, 1)]
    [InlineData(9, 1, 1)]
    [InlineData(8, 0, 1)]
    [InlineData(8, 1, 0)]
    [InlineData(8, 2, 1)]
    [InlineData(8, 1, 20)]
    public void RejectsInvalidCoordinates(int caret, int line, int column) =>
        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay("$value.Length", "$value.L", caret, line, column));
}
