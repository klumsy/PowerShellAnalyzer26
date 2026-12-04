using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.Tests;

public sealed class ExceptionRecordCompletionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal const string DraftAssignment = """
        $sample = 'offline'
        $report = try {
            $signal = [int]$sample
            [pscustomobject]@{ Station = 'North Ridge'; Reading = @{ SignalDb = $signal; Raw = $sample } }
        }
        catch {
            [pscustomobject]@{ Station = 'North Ridge'; Reading = @{ SignalDb = -90; Recovered = $true } }
        }
        finally {
            $sample = $null
        }
        """;

    internal const string WorkspaceProducer = """
        function Get-PsaRecoveryReading {
            param([string]$Sample)
            try {
                $signal = [int]$Sample
                return [pscustomobject]@{ Station = 'North Ridge'; Reading = @{ SignalDb = $signal; Raw = $Sample } }
            }
            catch {
                return [pscustomobject]@{ Station = 'North Ridge'; Reading = @{ SignalDb = -90; Recovered = $true } }
            }
            finally {
                $Sample = $null
            }
        }
        """;

    [Theory]
    [InlineData("$report.Reading.Sig^Typo", "SignalDb", "SigTypo")]
    [InlineData("$report | Select-Object -ExpandProperty Reading | Sort-Object Sig^Typo", "SignalDb", "SigTypo")]
    [InlineData("$report | Where-Object { $_.Reading.^ -lt -80 }", "SignalDb", "")]
    public async Task EditorAndReplInferCommonFieldsWithoutRunningTheTryOrCatch(string query, string name, string replaced)
    {
        var (source, caret) = WithCaret(DraftAssignment + "\n" + query);
        await using var session = new PowerShellSession("exception-record-completion");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var row = Assert.Single(rows, row => row.CompletionText == name && IsAssignment(row));
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.DoesNotContain(rows, row => row.CompletionText is "Raw" or "Recovered" && IsAssignment(row));
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("report"));
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("sample"));
    }

    [Fact]
    public async Task CompletedDraftProducesTheRecoveredReadingAndRetiresTheWitness()
    {
        var (source, caret) = WithCaret(DraftAssignment + "\n$report.Reading.Sig^Typo");
        await using var session = new PowerShellSession("exception-record-execution");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, Token),
            row => row.CompletionText == "SignalDb" && IsAssignment(row));
        var executable = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var events = await session.ExecuteAsync(new ExecutionRequest(executable), Token);
        var completed = new List<ExecutionCompletedEvent>();
        await foreach (var message in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(message);
            if (message is ExecutionCompletedEvent execution) completed.Add(execution);
        }
        Assert.Equal(new object?[] { -90 }, Assert.Single(completed).Summary.OutputObjects);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData("try { $signal = [int]$sample; @row } catch { @row }", 1)]
    [InlineData("try { @row; throw 'offline' } catch { @row } finally { @row }", 3)]
    [InlineData("try { return @row } finally { @row }; 'unreachable'", 2)]
    [InlineData("try { throw 'offline' } catch [InvalidOperationException] { @row; throw } catch { @row }", 1)]
    [InlineData("try { try { throw 'offline' } catch [InvalidOperationException] { @row; throw } } catch { @row }", 2)]
    [InlineData("try { switch -Wildcard ('A', 'B') { '*' { @row } 'B' { throw 'offline' } } } catch { @row }", 3)]
    [InlineData("switch ('A') { 'A' { try { @row; break } finally { @row } } default { @row } }; @row", 3)]
    public void ComputesAnUpperBoundWithoutCountingSuccessAndRecoveryAsSeparateRuns(string script, int expected)
    {
        var output = Assert.IsType<SourceRecordOutput.Output>(ReadFlow(script));
        Assert.Equal(expected, output.MaxRecords);
        Assert.Equal("Reading", Assert.Single(output.Record.Members).Key);
        Assert.Null(output.ExactRows);
    }

    [Theory]
    [InlineData("try { Get-OpaqueReading; @row } catch { @row }")]
    [InlineData("try { $sample = Get-OpaqueReading; @row } catch { @row }")]
    [InlineData("try { @row; throw (Get-ErrorText) } catch { @row }")]
    [InlineData("try { @row } catch { @row } finally { 'not a row' }")]
    [InlineData("try { @row } catch { trap { continue }; @row }")]
    [InlineData("try { @row } catch { [pscustomobject]@{ Different = 1 } }")]
    public void DeclinesOpaqueOutputAndDisjointBranches(string script) => Assert.Null(ReadFlow(script));

    [Theory]
    [InlineData("try { return [pscustomobject]@{ Station = 'North Ridge' } } catch {}")]
    [InlineData("try { [pscustomobject]@{ Station = 'North Ridge' } } catch {}\nSet-Variable report 1")]
    public async Task EscapingReturnsAndSubsequentWritesDoNotSupplyAnAssignment(string rightSide)
    {
        var (source, caret) = WithCaret("$report = " + rightSide + "\n$report.Sta^Typo");
        await using var session = new PowerShellSession("exception-record-unverified");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsAssignment);
    }

    [Fact]
    public async Task OnlyAnIndexWithinTheBoundCanBorrowTheSharedRecordShape()
    {
        const string source = """
            $report = try {
                [pscustomobject]@{ Station = 'Probe' }
                throw 'offline'
            } catch {
                [pscustomobject]@{ Station = 'Fallback' }
            } finally {
                [pscustomobject]@{ Station = 'Cleanup' }
            }
            """;
        await using var session = new PowerShellSession("exception-record-index-bounds");
        var within = WithCaret(source + "\n$report[2].Sta^Typo");
        var past = WithCaret(source + "\n$report[3].Sta^Typo");
        var result = Assert.Single(await session.CompleteEditorAsync(within.Source, within.Caret, Token), IsAssignment);
        Assert.Equal("Station", result.CompletionText);
        Assert.DoesNotContain(await session.CompleteEditorAsync(past.Source, past.Caret, Token), IsAssignment);
    }

    private static bool IsAssignment(CompletionItem row) =>
        row.SourceDiskWitness is not null && row.ToolTip.Contains("draft try/catch assignment", StringComparison.Ordinal);

    private static SourceRecordOutput.Output? ReadFlow(string text)
    {
        var ast = Parser.ParseInput(text.Replace("@row", "[pscustomobject]@{ Reading = 1 }", StringComparison.Ordinal), out _, out var errors);
        Assert.Empty(errors);
        return SourceRecordOutput.Read(ast, Token);
    }

    private static (string Source, int Caret) WithCaret(string text)
    {
        var caret = text.IndexOf('^');
        return (text.Remove(caret, 1), caret);
    }
}
