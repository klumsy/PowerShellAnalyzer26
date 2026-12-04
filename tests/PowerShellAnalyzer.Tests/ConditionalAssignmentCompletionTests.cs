using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ConditionalAssignmentCompletionTests
{
    internal const string IfAssignment = """
        $band = 'Ridge'
        $report = if ($band -eq 'Ridge') {
            [pscustomobject]@{ Band = 'Ridge'; Survey = @{ SignalDb = 42; TemperatureC = 8 } }
        } else {
            [pscustomobject]@{ Band = 'Harbor'; Survey = @{ SignalDb = 19; HumidityPercent = 72 } }
        }
        """;

    internal const string SwitchAssignment = """
        $report = switch ('Ridge', 'Harbor', 'Ignore') {
            'Ignore' { continue }
            'Ridge' {
                [pscustomobject]@{ Band = 'Ridge'; Survey = @{ SignalDb = 42; TemperatureC = 8 } }
                continue
            }
            default {
                [pscustomobject]@{ Band = 'Harbor'; Survey = @{ SignalDb = 19; HumidityPercent = 72 } }
            }
        }
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, "$report.Survey.Sig^Typo", "SignalDb", "SigTypo")]
    [InlineData(false, "$report | Where-Object { $_.Survey.^ -gt 30 }", "SignalDb", "")]
    [InlineData(false, "$report | Select-Object -Property Ba^Typo", "Band", "BaTypo")]
    [InlineData(true, "$report[0].Survey.Sig^Typo", "SignalDb", "SigTypo")]
    [InlineData(true, "foreach ($row in $report) { $row.Survey.Sig^Typo }", "SignalDb", "SigTypo")]
    [InlineData(true, "$report | Select-Object -ExpandProperty Survey | Sort-Object Sig^Typo", "SignalDb", "SigTypo")]
    public async Task EditorAndReplInferSharedFieldsWithoutRunningBranches(bool useSwitch, string query, string candidate, string replaced)
    {
        var (source, caret) = Draft((useSwitch ? SwitchAssignment : IfAssignment) + "\n" + query);
        await using var session = new PowerShellSession("conditional-assignment");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var item = Assert.Single(rows, row => row.CompletionText == candidate && row.SourceDiskWitness is not null);
            Assert.Contains("draft conditional assignment", item.ToolTip);
            Assert.Equal(replaced, source.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
            Assert.DoesNotContain(rows, row => row.CompletionText is "TemperatureC" or "HumidityPercent");
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("report"));
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("band"));
    }

    [Theory]
    [InlineData("$report.Survey.Temp^Typo")]
    [InlineData("$report[1].Ba^Typo")]
    [InlineData("$report = 3\n$report.Survey.Sig^Typo")]
    [InlineData("Set-Variable report 3\n$report.Survey.Sig^Typo")]
    [InlineData("& { $report.Survey.Sig^Typo }")]
    public async Task DoesNotOfferBranchSpecificOrStaleFields(string query)
    {
        var (source, caret) = Draft(IfAssignment + "\n" + query);
        await using var session = new PowerShellSession("conditional-assignment-unverified");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token),
            row => row.ToolTip.Contains("draft conditional assignment", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("return [pscustomobject]@{ Band = 'Harbor' }")]
    [InlineData("Write-Output ([pscustomobject]@{ Band = 'Harbor' })")]
    [InlineData("'not a record'")]
    public async Task DoesNotInferThroughEscapingOrUnverifiedBranchOutput(string otherwise)
    {
        var (source, caret) = Draft("$report = if ($true) { [pscustomobject]@{ Band = 'Ridge' } } else { " +
            otherwise + " }\n$report.Ba^Typo");
        await using var session = new PowerShellSession("conditional-assignment-unsafe-output");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token),
            row => row.ToolTip.Contains("draft conditional assignment", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CandidateMatchesExecutedOutputAndExpiresWhenTheVariableBecomesLive()
    {
        var (source, caret) = Draft(SwitchAssignment + "\nforeach ($row in $report) { $row.Survey.Sig^Typo }");
        await using var session = new PowerShellSession("conditional-assignment-live-binding");
        var item = Assert.Single(await session.CompleteEditorAsync(source, caret, Token),
            row => row.CompletionText == "SignalDb" && SourceRecordOutputCompletionTests.IsRecord(row));
        var executable = source.Remove(item.ReplacementIndex, item.ReplacementLength).Insert(item.ReplacementIndex, item.CompletionText);
        var events = await session.ExecuteAsync(new ExecutionRequest(executable), Token);
        var messages = new List<ExecutionCompletedEvent>();
        await foreach (var message in events.ReadAllAsync(Token))
        {
            Assert.True(message is not ErrorReceivedEvent, (message as ErrorReceivedEvent)?.Text);
            if (message is ExecutionCompletedEvent completed) messages.Add(completed);
        }
        Assert.Equal(new object?[] { 42, 19 }, Assert.Single(messages).Summary.OutputObjects);
        Assert.False(await item.SourceDiskWitness!.IsCurrentAsync(Token));
    }

    private static (string Source, int Caret) Draft(string text)
    {
        var caret = text.IndexOf('^');
        return (text.Remove(caret, 1), caret);
    }
}
