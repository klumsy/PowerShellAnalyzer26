using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ClrMemberSuffixCompletionTests
{
    [Theory]
    [InlineData("[math]::Ro^undTypo(4.25)", "RoundTypo", "Round(", CompletionKind.Method)]
    [InlineData("\"relay $([math]::Ro^undTypo(4.25)) done\"", "RoundTypo", "Round(", CompletionKind.Method)]
    [InlineData("([string]42).Su^bstringTypo(1)", "SubstringTypo", "Substring(", CompletionKind.Method)]
    [InlineData("$label = 'relay'; \"reading $($label.ToUp^perTypo()) ready\"", "ToUpperTypo", "ToUpper(", CompletionKind.Method)]
    [InlineData("[string]::Emp^tyTypo", "EmptyTypo", "Empty", CompletionKind.Property)]
    [InlineData("[System.Collections.Generic.List[string]]::ne^wTypo()", "newTypo", "new(", CompletionKind.Method)]
    public async Task RepairsOnlyTheFullMemberTokenOnBothSurfaces(string marked, string malformed, string completion, CompletionKind kind)
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("member suffix recovery");
        var caret = marked.IndexOf('^');
        var draft = marked.Remove(caret, 1);
        var start = draft.IndexOf(malformed, StringComparison.Ordinal);
        var command = await session.CompleteAsync(draft, caret, token);
        var editor = await session.CompleteEditorAsync(draft, caret, token);
        foreach (var rows in new[] { command, editor })
        {
            var row = Assert.Single(rows, item => item.CompletionText.Equals(completion, StringComparison.OrdinalIgnoreCase));
            Assert.StartsWith("CLR member on ", row.ToolTip);
            Assert.Equal((start, malformed.Length, kind), (row.ReplacementIndex, row.ReplacementLength, row.Kind));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
    }

    [Theory]
    [InlineData("'[math]::Ro^undTypo(4.25)'")]
    [InlineData("\"literal `$([math]::Ro^undTypo(4.25))\"")]
    [InlineData("# [math]::Ro^undTypo(4.25)")]
    [InlineData("(Get-DynamicText).ToUp^perTypo()")]
    [InlineData("[math]::$member^Name(4.25)")]
    [InlineData("[math]::Ro^undTypo[double](4.25)")]
    [InlineData("[math]::Ro^")]
    [InlineData("[math]::Ro^und(4.25)")]
    public async Task LeavesUnprovedOrAlreadySupportedSlotsToPowerShell(string marked)
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("native member boundaries");
        var caret = marked.IndexOf('^');
        var items = await session.CompleteEditorAsync(marked.Remove(caret, 1), caret, token);
        Assert.DoesNotContain(items, item => item.ToolTip.StartsWith("CLR member on ", StringComparison.Ordinal));
        if (marked is "[math]::Ro^" or "[math]::Ro^und(4.25)")
            Assert.Contains(items, item => item.CompletionText == "Round(" && item.SourceDiskWitness is null);
    }

    [Fact]
    public async Task WitnessRejectsRuntimeTypeChangesWithoutInvokingTheMember()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("changing member receiver");
        await RunAsync(session, "$label = 'relay'; $guard = 0", token);
        const string marked = "$label.Su^bstringTypo(($guard = 7))";
        var caret = marked.IndexOf('^');
        var draft = marked.Remove(caret, 1);
        var row = Assert.Single(await session.CompleteAsync(draft, caret, token), item => item.CompletionText == "Substring(");
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.Equal(0, Assert.IsType<int>(Assert.Single((await RunAsync(session, "$guard", token)).OutputObjects)));
        await RunAsync(session, "$label = 22", token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(draft, caret, token), item => item.CompletionText == "Substring(");
    }

    private static async Task<ExecutionSummary> RunAsync(PowerShellSession session, string source, CancellationToken token)
    {
        var stream = await session.ExecuteAsync(new(source), token);
        await foreach (var e in stream.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(e);
            if (e is ExecutionCompletedEvent completed) return completed.Summary;
        }
        throw new InvalidOperationException("PowerShell did not complete.");
    }
}
