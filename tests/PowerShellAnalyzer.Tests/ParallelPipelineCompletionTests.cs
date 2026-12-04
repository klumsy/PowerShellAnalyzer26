using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ParallelPipelineCompletionTests
{
    private const string Json = ForEachProjectionCompletionTests.Json;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(" | ForEach-Object -Parallel { $_.Packet.Rel^Old }")]
    [InlineData(" | % -ThrottleLimit:2 -Parallel:{$reading = $PSItem.Packet.Rel^Old; $reading}")]
    [InlineData(" | foreach -Parallel { $unit = 'db'; $reading = $_.Packet.Rel^Old; $reading } -UseNewRunspace")]
    [InlineData(" | ForEach-Object -Parallel { $_.Packet.Rel^Old } -AsJob")]
    [InlineData(" | ForEach-Object -Parallel { Write-Output -InputObject $_.Packet.Rel^Old }")]
    [InlineData(" | ForEach-Object -Parallel { if ($_.Packet.Rel^Old -eq 'Pier') { 'Matched' } }")]
    public async Task KnowsTheInputRecordInTheWorkerOnBothSurfacesWithoutRunningIt(string tail)
    {
        var (source, caret) = Unmark(Json + tail);
        await using var session = new PowerShellSession("parallel-input");
        foreach (var items in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var item = Assert.Single(items, item => item.ListItemText == "Relay Station");
            Assert.Equal("'Relay Station'", item.CompletionText);
            Assert.Equal("RelOld", source.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        }
    }

    [Theory]
    [InlineData(" | ForEach-Object -Parallel { $_.Packet } | Select-Object Rel^Old")]
    [InlineData(" | % -UseNewRunspace -Parallel { $PSItem.Packet } -TimeoutSeconds 30 | Select-Object Rel^Old")]
    public async Task CarriesCommonOutputFieldsThroughAParallelProjection(string tail)
    {
        var (source, caret) = Unmark(Json + tail);
        await using var session = new PowerShellSession("parallel-output");
        foreach (var items in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var item = Assert.Single(items, ForEachProjectionCompletionTests.IsExpanded);
            Assert.Equal("'Relay Station'", item.CompletionText);
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        }
    }

    [Theory]
    [InlineData(" | % -Parallel { $_ = ''; $_.Packet.Rel^Old }")]
    [InlineData(" | % -Parallel { $global:PSItem = ''; $_.Packet.Rel^Old }")]
    [InlineData(" | ForEach-Object -Parallel { . ./change-item.ps1; $_.Packet.Rel^Old }")]
    [InlineData(" | ForEach-Object -Parallel { $f = { $_.Packet.Rel^Old }; & $f }")]
    [InlineData(" | ForEach-Object -Parallel { $using:packet.Rel^Old }")]
    [InlineData(" | ForEach-Object -Parallel { Write-Output (Set-Variable -Name _ -Value 0) $_.Packet.Rel^Old }")]
    [InlineData(" | ForEach-Object -InputObject @{} -Parallel { $_.Packet.Rel^Old }")]
    [InlineData(" | ForEach-Object -Parallel { $_.Packet.Rel^Old } -ThrottleLimit $limit")]
    [InlineData(" | ForEach-Object -Parallel { $_.Packet } -AsJob | Select-Object Rel^Old")]
    [InlineData(" | ForEach-Object -Parallel { $_.Packet; throw 'do not run' } | Select-Object Rel^Old")]
    public async Task DoesNotInferAReboundInputNestedScopeJobOrOpaqueOutput(string tail)
    {
        var (source, caret) = Unmark(Json + tail);
        await using var session = new PowerShellSession("parallel-refusal");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token),
            item => item.ListItemText == "Relay Station" && item.SourceDiskWitness is not null);
    }

    [Fact]
    public async Task AcceptedWorkerAndProjectedFieldsMatchTheRealEngine()
    {
        await using var session = new PowerShellSession("parallel-native");
        foreach (var tail in new[]
        {
            " | ForEach-Object -Parallel { $relay = $PSItem.Packet.Rel^Old; $relay }",
            " | ForEach-Object -Parallel { $_.Packet } | Select-Object -ExpandProperty Rel^Old"
        })
        {
            var (source, caret) = Unmark(Json + tail);
            var item = Assert.Single(await session.CompleteEditorAsync(source, caret, Token),
                candidate => candidate.ListItemText == "Relay Station" && candidate.SourceDiskWitness is not null);
            var accepted = source.Remove(item.ReplacementIndex, item.ReplacementLength).Insert(item.ReplacementIndex, item.CompletionText);
            var values = await ForEachProjectionCompletionTests.ExecuteAsync(session, accepted, Token);
            Assert.Equal(["Alder", "Pier"], values.Cast<string>().Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task ParallelProjectionCannotUseInputOrderToResolveAnIndex()
    {
        const string rows = """
            $packets = @('[{"Packet":{"North Antenna":42}},{"Packet":{"South Antenna":43}}]' |
                ConvertFrom-Json | ForEach-Object -Parallel { $_.Packet })
            $packets[0].Nor^Old
            """;
        var (source, caret) = Unmark(rows);
        await using var session = new PowerShellSession("parallel-index");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token),
            item => item.ListItemText == "North Antenna" && item.SourceDiskWitness is not null);
    }

    [Theory]
    [InlineData("Set-Alias -Name '%' -Value Write-Output -Option AllScope -Force")]
    [InlineData("$PSDefaultParameterValues['ForEach-Object:AsJob'] = $true")]
    [InlineData("$WhatIfPreference = $true")]
    public async Task RetiresTheProjectionWhenTheParallelBindingChanges(string edit)
    {
        var (source, caret) = Unmark(Json + " | % -Parallel { $_.Packet } | Select-Object Rel^Old");
        await using var session = new PowerShellSession("parallel-binding");
        var item = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), ForEachProjectionCompletionTests.IsExpanded);
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        await ForEachProjectionCompletionTests.ExecuteAsync(session, edit, Token);
        Assert.False(await item.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), ForEachProjectionCompletionTests.IsExpanded);
    }

    private static (string Source, int Caret) Unmark(string source)
    {
        var caret = source.IndexOf('^');
        return (source.Remove(caret, 1), caret);
    }
}
