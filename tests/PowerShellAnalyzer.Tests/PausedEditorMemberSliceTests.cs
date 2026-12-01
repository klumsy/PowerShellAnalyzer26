using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedEditorMemberSliceTests
{
    [Theory]
    [InlineData("function Test-Example {\r\n\t$psaPausedValue.In^ # keep\r\n}", 2, 2)]
    [InlineData("  $result = $psaPausedValue.I^n # keep", 1, 3)]
    [InlineData("$result =\n  $psaPausedValue.In^", 1, 1)]
    [InlineData("$psaPausedValue.^In", 1, 1)]
    [InlineData("Write-Output $psaPausedValue.In^", 1, 1)]
    [InlineData("Write-Output 'first'; $psaPausedValue.In^", 1, 23)]
    [InlineData("if ($true) { $psaPausedValue.In^ }", 1, 14)]
    public void ProjectsExactSourceAtStoppedStatement(string markedSource, int line, int column)
    {
        var caret = markedSource.IndexOf('^');
        var source = markedSource.Remove(caret, 1);

        var slice = Assert.IsType<PausedEditorMemberSlice>(PausedEditorMemberSlice.TryCreate(source, caret, line, column));

        Assert.Equal("psaPausedValue", slice.ReceiverName);
        Assert.Equal(source.IndexOf("$psaPausedValue", StringComparison.Ordinal), slice.ReceiverStart);
        Assert.Equal(source.IndexOf(".In", StringComparison.Ordinal) + 1, slice.MemberStart);
        Assert.Equal(slice.MemberStart + 2, slice.MemberEnd);
        Assert.Equal("$psaPausedValue.In", source[slice.ReceiverStart..slice.MemberEnd]);
    }

    [Fact]
    public void MethodSliceEndsBeforeItsOpener()
    {
        const string source = "$value.Sub(1)";
        var opener = source.IndexOf('(');

        var slice = Assert.IsType<PausedEditorMemberSlice>(PausedEditorMemberSlice.TryCreate(source, opener, 1, 1));

        Assert.Equal("value", slice.ReceiverName);
        Assert.Equal(7, slice.MemberStart);
        Assert.Equal(opener, slice.MemberEnd);
        Assert.Equal("$value.Sub", source[slice.ReceiverStart..slice.MemberEnd]);
    }

    [Theory]
    [InlineData("${value}.", "value")]
    [InlineData("${value}?.", "value")]
    [InlineData("$local:value.", "local:value")]
    [InlineData("${LOCAL:value}?.", "LOCAL:value")]
    [InlineData("${value-with-dashes}.", "value-with-dashes")]
    [InlineData("${value with spaces}?.", "value with spaces")]
    [InlineData("${local:value.with-dots}?.", "local:value.with-dots")]
    public void AdmitsAnExactBracedOrLocalReceiver(string receiver, string variablePath)
    {
        var source = receiver + "In # keep";
        var slice = Assert.IsType<PausedEditorMemberSlice>(PausedEditorMemberSlice.TryCreate(source, receiver.Length + 2, 1, 1));
        Assert.Equal((variablePath, 0, receiver.Length, receiver.Length + 2),
            (slice.ReceiverName, slice.ReceiverStart, slice.MemberStart, slice.MemberEnd));
    }

    [Theory]
    [InlineData("$value[0].", "value", "0")]
    [InlineData("$value[-1]?.", "value", "-1")]
    [InlineData("${local:matrix name}[0][-1].", "local:matrix name", "0,-1")]
    [InlineData("$value[0x1].", "value", "1")]
    [InlineData("$value[ 0 ].", "value", "0")]
    public void AdmitsLiteralLocalArrayReceiversWithoutAllowingChangesToTheIndex(string receiver, string variablePath,
        string indexes)
    {
        var source = receiver + "In # keep";
        var draft = receiver + " # keep";
        var slot = Assert.IsType<PausedEditorMemberSlice>(
            PausedEditorMemberSlice.TryCreateOverlay(source, draft, receiver.Length, 1, 1));
        Assert.Equal((variablePath, 0, receiver.Length, receiver.Length),
            (slot.ReceiverName, slot.ReceiverStart, slot.MemberStart, slot.MemberEnd));
        Assert.All(slot.ReceiverAccesses, access => Assert.Null(access.Member));
        Assert.Equal(indexes, string.Join(",", slot.ReceiverAccesses.Select(access => access.Index)));
        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay(source,
            receiver.Replace("[", "[2", StringComparison.Ordinal) + "In # keep", receiver.Length + 1, 1, 1));
    }

    [Theory]
    [InlineData("$value.Status.")]
    [InlineData("${value}?.Status[-1].")]
    [InlineData("$value.'Work area'.Rows[0].")]
    [InlineData("$value.\"Work area\".Rows[0].")]
    public void AllowsOnlyTheFinalMemberToChangeOnAStoredReceiverChain(string receiver)
    {
        var frozen = receiver + "In # keep";
        var draft = receiver + "Inner # keep";
        var slot = Assert.IsType<PausedEditorMemberSlice>(
            PausedEditorMemberSlice.TryCreateOverlay(frozen, draft, receiver.Length + 5, 1, 1));
        Assert.Equal(("value", 0, receiver.Length, receiver.Length + 5),
            (slot.ReceiverName, slot.ReceiverStart, slot.MemberStart, slot.MemberEnd));
        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay(frozen, draft.Replace("value", "other", StringComparison.Ordinal),
            receiver.Length + 5, 1, 1));
    }

    [Theory]
    [InlineData("$value['Report']", "Report", ".")]
    [InlineData("$value[ \"Team's report\" ]", "Team's report", "?.")]
    [InlineData("$value['Team''s report']", "Team's report", ".")]
    [InlineData("$value['']", "", ".")]
    [InlineData("$value['0']", "0", ".")]
    public void ProjectsTheDecodedKeyWithoutAllowingItToChange(string receiver, string key, string memberOperator)
    {
        var frozen = receiver + memberOperator + "Name # keep";
        var draft = receiver + memberOperator + "Len # keep";
        var memberStart = receiver.Length + memberOperator.Length;
        var slot = Assert.IsType<PausedEditorMemberSlice>(
            PausedEditorMemberSlice.TryCreateOverlay(frozen, draft, memberStart + 2, 1, 1));
        Assert.Equal(key, Assert.Single(slot.ReceiverAccesses).Key);
        Assert.Equal((receiver.Length, memberStart, memberStart + 3),
            (slot.ReceiverEnd, slot.MemberStart, slot.MemberEnd));
        var changed = "$value['Changed']" + memberOperator + "Len # keep";
        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay(frozen, changed, changed.IndexOf("Len", StringComparison.Ordinal), 1, 1));
    }

    [Theory]
    [InlineData("[string]::", "Join")]
    [InlineData("[System.Console]::", "CancelKeyPress")]
    [InlineData("[System.Collections.Generic.Dictionary[string, int[]]]::", "new")]
    [InlineData("[int[,]]::", "new")]
    public void ProjectsOnlyTheMemberOnALiteralStaticReceiver(string receiver, string member)
    {
        var frozen = receiver + member + " # keep";
        var caret = receiver.Length + member.Length;
        var original = Assert.IsType<PausedEditorMemberSlice>(PausedEditorMemberSlice.TryCreate(frozen, caret, 1, 1));
        Assert.Null(original.ReceiverName);
        Assert.Equal((0, receiver.Length, caret), (original.ReceiverStart, original.MemberStart, original.MemberEnd));

        var draft = receiver + " # keep";
        var edited = Assert.IsType<PausedEditorMemberSlice>(
            PausedEditorMemberSlice.TryCreateOverlay(frozen, draft, receiver.Length, 1, 1));
        Assert.Equal((receiver.Length, receiver.Length), (edited.MemberStart, edited.MemberEnd));
        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay(frozen, draft.Replace("keep", "changed", StringComparison.Ordinal),
            receiver.Length, 1, 1));
        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay(frozen, "[object]::" + member + " # keep",
            "[object]::".Length, 1, 1));
        Assert.Null(PausedEditorMemberSlice.TryCreateOverlay(frozen, receiver[..^1] + member + " # keep",
            receiver.Length - 1, 1, 1));
    }

    [Theory]
    [InlineData("$value^.In", 1, 1)]
    [InlineData("$value.In ^# keep", 1, 1)]
    [InlineData("$value.In # ke^ep", 1, 1)]
    [InlineData("# $value.I^n", 1, 1)]
    [InlineData("$value.<# comment #>I^n", 1, 1)]
    [InlineData("$value.'I^n'", 1, 1)]
    [InlineData("$value.$na^me", 1, 1)]
    [InlineData("$value.Sub(^1)", 1, 1)]
    [InlineData("$value.Sub(1^)", 1, 1)]
    [InlineData("$value.Sub($other.I^n)", 1, 1)]
    [InlineData("$value.I^n.More", 1, 1)]
    [InlineData("$value.Make().Mo^re", 1, 1)]
    [InlineData("$value.$key.Mo^re", 1, 1)]
    [InlineData("$value.\"$key\".Mo^re", 1, 1)]
    [InlineData("$value.<# member #>Status.Mo^re", 1, 1)]
    [InlineData("$value.PSObject.Mo^re", 1, 1)]
    [InlineData("$value[$index].I^n", 1, 1)]
    [InlineData("$value[(Get-Index)].I^n", 1, 1)]
    [InlineData("$value[0,1].I^n", 1, 1)]
    [InlineData("$value[0..1].I^n", 1, 1)]
    [InlineData("$value[\"$index\"].I^n", 1, 1)]
    [InlineData("$value[\"$($index)\"].I^n", 1, 1)]
    [InlineData("$value[<# key #>'Report'].I^n", 1, 1)]
    [InlineData("$value[1L].I^n", 1, 1)]
    [InlineData("$value[<# index #>0].I^n", 1, 1)]
    [InlineData("${value}?[0].I^n", 1, 1)]
    [InlineData("$global:value[0].I^n", 1, 1)]
    [InlineData("(Get-Thing)[0].I^n", 1, 1)]
    [InlineData("(Get-Thing).I^n", 1, 1)]
    [InlineData("$(Get-Thing).I^n", 1, 1)]
    [InlineData("$type::Jo^in", 1, 1)]
    [InlineData("([string])::Jo^in", 1, 1)]
    [InlineData("[string]::'Jo^in'", 1, 1)]
    [InlineData("[string]::<# keep #>Jo^in", 1, 1)]
    [InlineData("[System.String, System.Private.CoreLib]::Jo^in", 1, 1)]
    [InlineData("[System.Collections.Generic.List[[System.String, System.Private.CoreLib]]]::ne^w", 1, 1)]
    [InlineData("[System.Collections.Generic.Dictionary[string, int[]], Unknown.Assembly]::ne^w", 1, 1)]
    [InlineData("[int[,], Unknown.Assembly]::ne^w", 1, 1)]
    [InlineData("[string, Unknown.Assembly]; [string]::Jo^in", 1, 29)]
    [InlineData("[string]::Jo^in; [string, Unknown.Assembly]", 1, 1)]
    [InlineData("${value?}.I^n", 1, 1)]
    [InlineData("$value?.I^n", 1, 1)]
    [InlineData("${va`lue}?.I^n", 1, 1)]
    [InlineData("${val` ue}?.I^n", 1, 1)]
    [InlineData("${local:prefs:theme}.I^n", 1, 1)]
    [InlineData("${value with spaces}?.I^n", 1, 3)]
    [InlineData("${value}?.<# comment #>I^n", 1, 1)]
    [InlineData("$global:value.I^n", 1, 1)]
    [InlineData("${global:value}?.I^n", 1, 1)]
    [InlineData("$script:value.I^n", 1, 1)]
    [InlineData("$env:value.I^n", 1, 1)]
    [InlineData("$using:value.I^n", 1, 1)]
    [InlineData("$value.I^n = 42", 1, 1)]
    [InlineData("$result = $value.I^n", 1, 11)]
    [InlineData("Write-Output 'first'; $value.I^n", 1, 1)]
    [InlineData("$value.I^n; Write-Output 'second'", 1, 12)]
    [InlineData("$first.In\r\n$value.I^n", 1, 1)]
    [InlineData("  $value.I^n", 1, 1)]
    [InlineData("if ($true) { $value.I^n }", 1, 1)]
    [InlineData("Write-Output { $value.I^n }", 1, 1)]
    [InlineData("'first' | Write-Output $value.I^n", 1, 1)]
    [InlineData("$value.^", 1, 1)]
    [InlineData("$value.I^n\n{", 1, 1)]
    [InlineData("using module 'PausedEditorNoDiscovery'\n$value.I^n", 2, 1)]
    [InlineData("using assembly 'PausedEditorNoDiscovery'\n$value.I^n", 2, 1)]
    [InlineData("#requires -Modules PausedEditorNoDiscovery\n$value.I^n", 2, 1)]
    public void RejectsUnprovedSlices(string markedSource, int line, int column)
    {
        var caret = markedSource.IndexOf('^');
        Assert.Null(PausedEditorMemberSlice.TryCreate(markedSource.Remove(caret, 1), caret, line, column));
    }

    [Theory]
    [InlineData(-1, 1, 1)]
    [InlineData(10, 1, 1)]
    [InlineData(9, 0, 1)]
    [InlineData(9, 1, 0)]
    public void RejectsInvalidCoordinates(int caret, int line, int column) =>
        Assert.Null(PausedEditorMemberSlice.TryCreate("$value.In", caret, line, column));
}
