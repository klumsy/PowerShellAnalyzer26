using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ForEachRecordCompletionTests
{
    internal const string Seed = """
        $samples = @(
            [pscustomobject]@{ Site = 'Alder Ridge'; Reading = @{ SignalDb = -42; NoiseFloor = -84 }; State = 'Ready' }
            [pscustomobject]@{ Site = 'North Pier'; Reading = @{ SignalDb = -53; RetryCount = 2 }; State = 'Ready' }
        )
        """;

    internal const string Iteration = """
        foreach ($sample in $samples) {
            if ($sample.State -eq 'Skip') { continue }
            [pscustomobject]@{ 'Relay Station' = $sample.Site; Reading = $sample.Reading }
        }
        """;

    internal const string Assignment = Seed + "\n$report = @(\n" + Iteration + "\n)";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("$report[1].Reading.Sig^Typo", "SignalDb", "SigTypo")]
    [InlineData("$report | Select-Object -Property Rel^Typo", "'Relay Station'", "RelTypo")]
    [InlineData("$report | Select-Object -ExpandProperty Reading | Sort-Object -Property Sig^Typo", "SignalDb", "SigTypo")]
    [InlineData("foreach ($row in $report) { $row.Reading.Sig^Typo }", "SignalDb", "SigTypo")]
    public async Task PointsBothSurfacesToCommonFieldsEmittedByALiteralLoop(string expression, string expected, string original)
    {
        var (text, caret) = Draft(Assignment + "\n" + expression);
        await using var session = new PowerShellSession("foreach-record-fields");
        var replies = new[] { await session.CompleteEditorAsync(text, caret, Token), await session.CompleteAsync(text, caret, Token) };
        foreach (var reply in replies)
        {
            var row = Assert.Single(reply, row => IsLoopAssignment(row) && row.CompletionText == expected);
            Assert.Equal(original, text.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
            Assert.DoesNotContain(reply, row => row.CompletionText is "NoiseFloor" or "RetryCount" && IsLoopAssignment(row));
        }

        foreach (var name in new[] { "sample", "samples", "report" })
            Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable(name));
    }

    [Fact]
    public async Task AnUnwrappedLoopAssignmentExposesTheSameFields()
    {
        var (text, caret) = Draft(Seed + "\n$report = " + Iteration + "\n$report[0].Reading.Sig^Typo");
        await using var session = new PowerShellSession("foreach-record-unwrapped");
        Assert.Equal("SignalDb", Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsLoopAssignment).CompletionText);
    }

    [Fact]
    public async Task TheCompletedLoopExecutesNativelyAndRetiresTheDraftWitness()
    {
        var (text, caret) = Draft(Assignment + "\nforeach ($row in $report) { $row.Reading.Sig^Typo }");
        await using var session = new PowerShellSession("foreach-record-run");
        var row = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), candidate => IsLoopAssignment(candidate));
        var executable = text.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var stream = await session.ExecuteAsync(new ExecutionRequest(executable), Token);
        var events = new List<ExecutionCompletedEvent>();
        await foreach (var message in stream.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(message);
            if (message is ExecutionCompletedEvent completed) events.Add(completed);
        }
        Assert.Equal(new object?[] { -42, -53 }, Assert.Single(events).Summary.OutputObjects);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task ModuleLoopCompletionChecksTheRealProducerAndVariableBindings()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var producer = "function Get-PsaInventory {\n" + Seed + "\n" + Iteration + "\n}";
        await File.WriteAllTextAsync(files.ModulePath, producer, Token);
        var (text, caret) = Draft("Import-Module -Name \"$PSScriptRoot/Route.psm1\"\n" +
            "(Get-PsaInventory)[0].Reading.Sig^Typo");
        var request = new WorkspaceCompletionRequest(files.Root, new(files.CallerPath, text, 1), caret, []);
        await using var session = new PowerShellSession("foreach-record-module");
        var item = Assert.Single(await session.CompleteEditorAsync(request, Token), row =>
            row.CompletionText == "SignalDb" && row.SourceDiskWitness is not null);
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaInventory", CommandTypes.Function, false));

        await File.WriteAllTextAsync(files.ModulePath, producer.Replace("SignalDb", "PeakDb", StringComparison.Ordinal), Token);
        Assert.False(await item.SourceDiskWitness.IsCurrentAsync(Token));
        var (fresh, at) = Draft(text.Replace("SigTypo", "Pe^Typo", StringComparison.Ordinal));
        var changed = request with { Caller = new(files.CallerPath, fresh, 2), CaretOffset = at };
        var updated = Assert.Single(await session.CompleteEditorAsync(changed, Token), row => row.CompletionText == "PeakDb");
        session.NativeRunspace.SessionStateProxy.SetVariable("sample", 0);
        Assert.False(await updated.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(changed, Token), row => row.SourceDiskWitness is not null &&
            row.CompletionText == "PeakDb");
    }

    [Theory]
    [InlineData("foreach ($item in 1..3) { @row; continue; 'unreachable' }; @row", 4)]
    [InlineData("foreach ($item in @(4..2)) { @row; break }; @row", 2)]
    [InlineData("foreach ($item in -2..0) { foreach ($metric in 2..4) { @row } }", 9)]
    [InlineData("foreach ($item in $null) { Get-UnknownOutput }; @row", 1)]
    [InlineData("try { foreach ($item in 1..5) { @row; throw 'stopped' } } catch { @row }", 2)]
    [InlineData("foreach ($item in 1..5) { return @row }; 'unreachable'", 1)]
    [InlineData("foreach ($item in @(@{ Bands = @('VHF','UHF') })) { foreach ($band in $item.Bands) { @row } }", 2)]
    public void CountsEmissionsAcrossBoundedLoopsAndTheirExits(string script, int expected)
    {
        var output = Assert.IsType<SourceRecordOutput.Output>(ReadFlow(script));
        Assert.Equal(expected, output.MaxRecords);
        Assert.Null(output.ExactRows);
    }

    [Theory]
    [InlineData("foreach ($item in (Get-UnknownOutput)) { @row }")]
    [InlineData("foreach ($item in $unknown) { @row }")]
    [InlineData("foreach ($item in 1..999999) { @row }")]
    [InlineData("[int]$item = 1; foreach ($item in @(@{ A = 1 })) { @row }")]
    [InlineData("foreach ($item in 1..3) { $item = 1; @row }")]
    [InlineData("foreach ($item in 1..3) { foreach ($item in 1..3) { @row } }")]
    [InlineData("foreach ($item in 1..3) { Get-UnknownOutput; @row }")]
    [InlineData("foreach ($item in 1..3) { @row; break outer }")]
    [InlineData(":outer foreach ($item in 1..3) { @row }")]
    public void DeclinesUnprovedIterationAndShapeChanges(string script) => Assert.Null(ReadFlow(script));

    [Fact]
    public async Task DoesNotOfferBranchSpecificFieldsOrIndexesPastTheLoopBound()
    {
        await using var session = new PowerShellSession("foreach-record-boundary");
        foreach (var expression in new[] { "$report[2].Reading.Sig^Typo", "$report[0].Reading.Noise^Typo", "$report[0].Reading.Retry^Typo" })
        {
            var (text, caret) = Draft(Assignment + "\n" + expression);
            Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsLoopAssignment);
        }
        var (function, index) = Draft("function Get-PsaInventory {\n" + Seed + "\n" + Iteration +
            "\n}\n(Get-PsaInventory)[2].Reading.Sig^Typo");
        Assert.DoesNotContain(await session.CompleteEditorAsync(function, index, Token), row =>
            row.SourceDiskWitness is not null && row.CompletionText == "SignalDb");
    }

    private static bool IsLoopAssignment(CompletionItem row) => row.SourceDiskWitness is not null &&
        row.ToolTip.Contains("draft foreach assignment", StringComparison.Ordinal);

    private static SourceRecordOutput.Output? ReadFlow(string text)
    {
        var script = Parser.ParseInput(text.Replace("@row", "[pscustomobject]@{ SignalDb = -40 }", StringComparison.Ordinal),
            out _, out var errors);
        Assert.Empty(errors);
        return SourceRecordOutput.Read(script, Token);
    }

    private static (string Text, int Caret) Draft(string text)
    {
        var caret = text.IndexOf('^');
        return (text.Remove(caret, 1), caret);
    }
}
