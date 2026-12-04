using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class TeeVariableCompletionTests
{
    internal const string Capture = OutVariableCompletionTests.Json + " | ConvertFrom-Json | Tee-Object -Variable relayRows";
    private const string SingleCapture = "'{\"Link\":{\"Signal dB\":-38}}' | ConvertFrom-Json | Tee-Object -Variable:relayRows";

    [Theory]
    [InlineData(Capture + " | Select-Object Station | Out-Null\n$relayRows[1].Link.Sig^Old # keep", "SigOld", "'Signal dB'")]
    [InlineData(SingleCapture + " | Out-Null\n$relayRows.Link.Sig^Old", "SigOld", "'Signal dB'")]
    [InlineData(Capture + " | Out-Null\n$relayRows.Sta^Old", "StaOld", "Station")]
    [InlineData(Capture + " | Out-Null\n$relayRows.Len^Old", "LenOld", "Length")]
    [InlineData(OutVariableCompletionTests.Json + " | ConvertFrom-Json | Where-Object { $_.Station -ne 'Pier' } | Tee-Object -Variable relayRows | Out-Null\n$relayRows.Sta^Old", "StaOld", "Station")]
    [InlineData(Capture + " | Out-Null\n$relayRows | Sort-Object -Property Sta^Old", "StaOld", "Station")]
    [InlineData(Capture + " | Out-Null\nforeach ($site in $relayRows) { $site.Link.Sig^Old }", "SigOld", "'Signal dB'")]
    [InlineData(Capture + " | Where-Object { $_.Link.Sig^Old -lt -40 }", "SigOld", "'Signal dB'")]
    [InlineData("[pscustomobject]@{ Station='Alder' } | Tee-Object -Variable relayRows | Select-Object Sta^Old", "StaOld", "Station")]
    [InlineData(ProjectedRecordCompletionTests.Producer + "Get-StationSurvey | Tee-Object -Variable relayRows | Out-Null\n$relayRows[0].Link.Sig^Old", "SigOld", "'Signal Strength'")]
    public async Task BothSurfacesCompleteThroughTheTeeWithoutExecutingTheDraft(string marked, string replaced, string inserted)
    {
        var (source, caret) = Unmark(marked);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("tee-variable-completion");
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(rows, candidate => candidate.CompletionText == inserted && candidate.SourceDiskWitness is not null);
            Assert.Equal(replaced, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.PSVariable.Get("relayRows"));
    }

    [Theory]
    [InlineData(Capture + " | Select-Object -First 1 | Out-Null\n$relayRows[1].Sta^Old")]
    [InlineData(Capture + " | ForEach-Object { $relayRows.Sta^Old }")]
    [InlineData(Capture + " | Out-Null\n$relayRows[2].Sta^Old")]
    [InlineData(Capture + " | Out-Null\n$relayRows = @(); $relayRows[0].Sta^Old")]
    [InlineData("function Tee-Object {}\n" + Capture + " | Out-Null\n$relayRows[0].Sta^Old")]
    [InlineData("$WhatIfPreference = $true\n" + Capture + " | Out-Null\n$relayRows[0].Sta^Old")]
    [InlineData(OutVariableCompletionTests.Json + " | ConvertFrom-Json | Tee-Object -Variable $name | Out-Null\n$relayRows[0].Sta^Old")]
    [InlineData(OutVariableCompletionTests.Json + " | ConvertFrom-Json | Tee-Object -Variable relayRows -InputObject $null | Out-Null\n$relayRows[0].Sta^Old")]
    public async Task DoesNotInferAnUnprovedStoredValue(string marked)
    {
        var (source, caret) = Unmark(marked);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("tee-variable-unproved");
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsTeeCapture);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, token), IsTeeCapture);
    }

    [Theory]
    [InlineData("function Tee-Object { throw 'shadowed' }")]
    [InlineData("$WhatIfPreference = $true")]
    [InlineData("$ConfirmPreference = 'Medium'")]
    [InlineData("$relayRows = @()")]
    public async Task AChangedRunspaceBindingRejectsAnAlreadyOfferedRow(string change)
    {
        var (source, caret) = Unmark(Capture + " | Out-Null\n$relayRows[1].Link.Sig^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("tee-variable-witness");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsTeeCapture);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), IsTeeCapture);
    }

    [Theory]
    [InlineData(SingleCapture, "", -38, "PSCustomObject")]
    [InlineData(Capture, "[1]", -62, "Object[]")]
    public async Task AcceptedTextReadsTheOriginalRecordOnTheRealEngine(string capture, string index, long signal, string storedType)
    {
        var (source, caret) = Unmark(capture + " | Out-Null\n$relayRows" + index + ".Link.Sig^Old\n$relayRows.GetType().Name");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("tee-variable-engine");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), IsTeeCapture);
        var edited = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        Assert.Equal([signal, storedType], (await ExecuteAsync(session, edited)).Select(item => PSObject.AsPSObject(item!).BaseObject));
    }

    [Fact]
    public async Task ProjectedFieldsSurviveABoundTeeAliasAndRejectARebind()
    {
        const string marked = "Get-Process | Select-Object @{N='ProcessLabel';E={$_.Name}} | Split-Relay -Variable saved | Sort-Object -Property ProcessL^Old";
        var (source, caret) = Unmark(marked);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("tee-projected-fields");
        await ExecuteAsync(session, "Set-Alias -Name Split-Relay -Value Tee-Object");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, token), item => item.CompletionText == "ProcessLabel");
        Assert.Equal("ProcessLOld", source.Substring(row.ReplacementIndex, row.ReplacementLength));
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await ExecuteAsync(session, "Set-Alias -Name Split-Relay -Value Out-Null");
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), item => item.CompletionText == "ProcessLabel");
    }

    [Fact]
    public async Task WorkspaceCaptureStillChecksTheOriginalDataFile()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(files.Root, "relay [east].json");
        await File.WriteAllTextAsync(path, """{"Link":{"Signal dB":-38}}""", token);
        await using var session = new PowerShellSession("tee-workspace-data", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        var request = files.Request("Get-Content -Raw -LiteralPath './relay [east].json' | ConvertFrom-Json | " +
            "Microsoft.PowerShell.Utility\\Tee-Object -Variable relayRows | Out-Null\n$relayRows.Link.Sig^Old");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsTeeCapture);
        Assert.Equal("'Signal dB'", row.CompletionText);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await File.WriteAllTextAsync(path, """{"Link":{"Noise dB":-56}}""", token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), IsTeeCapture);
    }

    internal static bool IsTeeCapture(CompletionItem row) => row.ToolTip.StartsWith("Tee-Object capture", StringComparison.Ordinal);

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var token = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(script), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.True(item is not ErrorReceivedEvent, item is ErrorReceivedEvent error ? error.Text : null);
            if (item is ExecutionCompletedEvent complete) return complete.Summary.OutputObjects;
        }
        throw new InvalidOperationException("The PowerShell pipeline did not complete.");
    }
}
