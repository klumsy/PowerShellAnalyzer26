using System.Management.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CalculatedPipelineCompletionTests
{
    private const string Setup = """
        $global:psaPipelineRows = @([pscustomobject]@{ Total = 5 })
        $global:psaProjectionRuns = 0
        Set-Alias psa-select Select-Object
        Set-Alias psa-map ForEach-Object
        """;

    private const string Producer = """
        $psaPipelineRows | psa-select -Property Total, @{ n='Psa Invoice Total'; e={ $global:psaProjectionRuns++; $_.Total } } |
        """ + " ";

    private const string StoredProducer = Producer + "Sort-Object -Property Total | Select-Object -First 4";

    private const string RecordBody = "{ [pscustomobject]@{ 'Psa Billing Total' = $( $global:psaProjectionRuns++; $_.Total ); Band = 'Passed' } }";

    [Theory]
    [InlineData("$psaPipelineRows | psa-map ", " | Sort-Object -Property Psa^Wrong", "PsaWrong")]
    [InlineData("$mapped = $psaPipelineRows | psa-map -Process:", "\n$mapped[0].Psa^Wrong", "PsaWrong")]
    [InlineData("($psaPipelineRows | psa-map -Process ", " | Sort-Object Band).Psa^Wrong", "PsaWrong")]
    [InlineData("$psaPipelineRows | psa-map ", " | Where-Object { $_.'Psa^ Wrong' -gt 0 }", "'Psa Wrong'")]
    public async Task CompletesRecordMapFieldsAcrossPipelineAndAssignedUses(string prefix, string suffix, string replaced)
    {
        await using var session = new PowerShellSession("pipeline-record-map");
        await LoadAsync(session);
        var (source, caret) = Unmark(prefix + RecordBody + suffix);
        foreach (var results in new[]
        {
            await session.CompleteAsync(source, caret, Token),
            await session.CompleteEditorAsync(source, caret, Token)
        })
        {
            var field = Assert.Single(results, item => item.ListItemText == "Psa Billing Total");
            Assert.Equal("'Psa Billing Total'", field.CompletionText);
            Assert.Equal(replaced, source.Substring(field.ReplacementIndex, field.ReplacementLength));
            Assert.True(await field.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Theory]
    [InlineData("psa-map { [pscustomobject]@{ Band = $_.Psa^Wrong } }")]
    [InlineData("psa-map -Process: { [pscustomobject]@{ Band = $PSItem.'Psa^ Wrong' } }")]
    [InlineData("psa-map -Process { [pscustomobject]@{ Band = $_.Psa^Wrong * 2 } }")]
    public async Task CompletesTheInputFieldInsideALiteralMapExpression(string map)
    {
        await using var session = new PowerShellSession("pipeline-record-map-input");
        await LoadAsync(session);
        var (source, caret) = Unmark(Producer + map);
        foreach (var matches in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var field = Assert.Single(matches, item => item.ListItemText == "Psa Invoice Total");
            Assert.Equal("'Psa Invoice Total'", field.CompletionText);
            Assert.True(await field.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Theory]
    [InlineData("$psaPipelineRows | psa-map -Begin { 0 } -Process { [pscustomobject]@{ PsaMapField = 1 } } | Sort-Object -Property Psa^")]
    [InlineData("$psaPipelineRows | psa-map { 0; [pscustomobject]@{ PsaMapField = 1 } } | Sort-Object -Property Psa^")]
    [InlineData("$psaPipelineRows | psa-map { [pscustomobject]@{ $key = 1; PsaMapField = 2 } } | Sort-Object -Property Psa^")]
    [InlineData("$psaPipelineRows | psa-map { [pscustomobject]@{ PsaMapField = 1; PSObject = 2 } } | Sort-Object -Property Psa^")]
    [InlineData("$psaPipelineRows | psa-map -Parallel { [pscustomobject]@{ PsaMapField = 1 } } | Sort-Object -Property Psa^")]
    [InlineData("$psaPipelineRows | Sort-Object -Property { [pscustomobject]@{ PsaMapField = 1 } } | Sort-Object -Property Psa^")]
    [InlineData("class pscustomobject {}\n$psaPipelineRows | psa-map { [pscustomobject]@{ PsaMapField = 1 } } | Sort-Object -Property Psa^")]
    public async Task DoesNotInventFieldsForAnUnprovedRecordMap(string marked)
    {
        await using var session = new PowerShellSession("unproved-record-map");
        await LoadAsync(session);
        var (source, caret) = Unmark(marked);
        var native = NativeRows(session, source, caret);
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Fact]
    public async Task MapCompletionDoesNotReadPastAnEarlierEffectfulField()
    {
        await using var session = new PowerShellSession("record-map-input-scope");
        await LoadAsync(session);
        var (source, caret) = Unmark(Producer + "psa-map { [pscustomobject]@{ Earlier = $( $_ = 0 ); Band = $_.Psa^Wrong } }");
        Assert.Equal(NativeRows(session, source, caret), await session.CompleteEditorAsync(source, caret, Token));
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Fact]
    public async Task RecordMapWitnessChecksAliasAndExactNativeFieldWithoutInvokingTheMap()
    {
        await using var session = new PowerShellSession("pipeline-record-map-binding");
        await LoadAsync(session);
        var (source, caret) = Unmark("$psaPipelineRows | psa-map " + RecordBody + " | Select-Object -ExpandProperty Psa^Wrong");
        var field = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), item => item.ListItemText == "Psa Billing Total");
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
        Assert.True(await field.SourceDiskWitness!.IsCurrentAsync(Token));

        using var engine = System.Management.Automation.PowerShell.Create();
        engine.Runspace = session.NativeRunspace;
        var accepted = source[..field.ReplacementIndex] + field.CompletionText + source[(field.ReplacementIndex + field.ReplacementLength)..];
        Assert.Equal(5, Assert.Single(engine.AddScript(accepted).Invoke<int>()));
        Assert.False(engine.HadErrors);
        Assert.Equal(1, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));

        engine.Commands.Clear();
        engine.AddScript("Set-Alias psa-map Where-Object -Scope Global").Invoke();
        Assert.False(engine.HadErrors);
        Assert.False(await field.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, Token), item => item.ListItemText == "Psa Billing Total");
    }

    [Theory]
    [InlineData("({0}).Psa^Typo", "PsaTypo")]
    [InlineData("@({0})[0].'Psa^ Typo'", "'Psa Typo'")]
    [InlineData("$summary = {0}\n$summary.Psa^Typo", "PsaTypo")]
    [InlineData("$summary = @({0})\n$unrelated = 3\n$summary[0].^", "")]
    [InlineData("$summary = ({0})\n$summary | Where-Object {{ $_.Total -gt 0 }} | Group-Object -Property Psa^Typo", "PsaTypo")]
    [InlineData("$summary = {0}\n($summary | Select-Object -First 1).Psa^Typo", "PsaTypo")]
    [InlineData("function Show-Summary {{\n$summary = {0}\n$summary[0].Psa^Typo\n}}", "PsaTypo")]
    public async Task CompletesVerifiedProjectedResultAfterTheProducingPipeline(string format, string replaced)
    {
        await using var session = new PowerShellSession("projected-pipeline-result");
        await LoadAsync(session);
        var (source, caret) = Unmark(string.Format(format, StoredProducer));
        Assert.DoesNotContain(NativeRows(session, source, caret), row => row.ListItemText == "Psa Invoice Total");
        var command = await session.CompleteAsync(source, caret, Token);
        var editor = await session.CompleteEditorAsync(source, caret, Token);
        foreach (var items in new[] { command, editor })
        {
            var item = Assert.Single(items, candidate => candidate.ListItemText == "Psa Invoice Total");
            Assert.Equal("'Psa Invoice Total'", item.CompletionText);
            Assert.Equal(replaced, source.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Theory]
    [InlineData("$summary = 'Replaced'\n$summary.Psa^")]
    [InlineData("$summary.PSObject.Properties.Remove('Psa Invoice Total')\n$summary.Psa^")]
    [InlineData("if ($true) { $summary.Psa^ }")]
    [InlineData("$summary | Out-String | Sort-Object -Property Psa^")]
    [InlineData("($summary | Select-Object -ExpandProperty Total).Psa^")]
    [InlineData("$summary[$index].Psa^")]
    public async Task DoesNotCarryProjectedFieldsAcrossUnprovenUses(string suffix)
    {
        await using var session = new PowerShellSession("unproved-pipeline-result");
        await LoadAsync(session);
        var (source, caret) = Unmark("$summary = " + StoredProducer + "\n" + suffix);
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), row => row.ListItemText == "Psa Invoice Total");
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Fact]
    public async Task SdkCarriesOrdinaryPropertiesButNotCalculatedNamesIntoTheNextStage()
    {
        await using var session = new PowerShellSession("calculated-pipeline");
        await LoadAsync(session);
        var (plain, plainCaret) = Unmark("$psaPipelineRows | Select-Object Total | Sort-Object -Property Tot^");
        var native = NativeRows(session, plain, plainCaret);
        Assert.Equal("Total", Assert.Single(native).CompletionText);
        Assert.Equal(native, await session.CompleteAsync(plain, plainCaret, Token));
        Assert.Equal(native, await session.CompleteEditorAsync(plain, plainCaret, Token));

        var (text, caret) = Unmark(Producer + "Sort-Object -Property Psa^");
        Assert.Empty(NativeRows(session, text, caret));
        var result = Assert.Single(await session.CompleteAsync(text, caret, Token));
        Assert.Equal("'Psa Invoice Total'", result.CompletionText);
        Assert.Equal("Psa Invoice Total", result.ListItemText);
        Assert.Equal(CompletionKind.Property, result.Kind);
        Assert.Equal(caret - 3, result.ReplacementIndex);
        Assert.Equal(3, result.ReplacementLength);
        var editor = Assert.Single(await session.CompleteEditorAsync(text, caret, Token));
        Assert.Equal(result with { SourceDiskWitness = null }, editor with { SourceDiskWitness = null });
        Assert.True(await result.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Fact]
    public async Task SupportsExactPropertyConsumersAndEscapesLiteralNames()
    {
        await using var session = new PowerShellSession("calculated-pipeline-consumers");
        await LoadAsync(session);
        foreach (var use in new[]
        {
            "Sort-Object -Property:Psa^",
            "Group-Object -Property Psa^",
            "Where-Object -Property Psa^",
            "Measure-Object -Property Psa^",
            "Select-Object -ExpandProperty Psa^",
            "ForEach-Object -MemberName Psa^",
            "ForEach-Object -Process { $_.Psa^ }",
            "? -FilterScript { $_.Psa^ }"
        })
        {
            var (source, caret) = Unmark(Producer + use);
            Assert.Equal("Psa Invoice Total", Assert.Single(await session.CompleteAsync(source, caret, Token)).ListItemText);
        }

        var (quoted, quotedCaret) = Unmark("""
            $psaPipelineRows | Select-Object @{Label='Psa''s total'; Expression='Total'}, @{Name='PsaBudget'; Expression={ 1 }} | Sort-Object -Property Psa^
            """);
        var matches = await session.CompleteAsync(quoted, quotedCaret, Token);
        Assert.Equal(["'Psa''s total'", "PsaBudget"], matches.Select(item => item.CompletionText));
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Fact]
    public async Task AShadowedProjectionOrConsumerNeverAddsCandidates()
    {
        await using var session = new PowerShellSession("calculated-pipeline-shadowing");
        await LoadAsync(session);
        var (draft, draftCaret) = Unmark("function Select-Object {}\n" + Producer + "Sort-Object -Property Psa^");
        Assert.Empty(NativeRows(session, draft, draftCaret));
        Assert.Empty(await session.CompleteEditorAsync(draft, draftCaret, Token));

        var events = await session.ExecuteAsync(new ExecutionRequest("function global:Sort-Object { throw 'do not call' }"), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
        await session.GetPromptTextAsync(Token);
        var (live, liveCaret) = Unmark(Producer + "Sort-Object -Property Psa^");
        Assert.Empty(NativeRows(session, live, liveCaret));
        Assert.Empty(await session.CompleteAsync(live, liveCaret, Token));
    }

    [Theory]
    [InlineData("$rows | Select-Object @{n=$label;e={ 1 }} | Sort-Object -Property Psa^")]
    [InlineData("$rows | Select-Object @{n='PsaName';e={ 1 }},PsaName | Sort-Object -Property Psa^")]
    [InlineData("$rows | Select-Object @{n='PsaName';e={ 1 }} | Where-Object { $_ = 1; $_.Psa^ }")]
    [InlineData("$rows | Select-Object @{n='PsaName';e={ 1 }} | Where-Object { & { $_.Psa^ } }")]
    [InlineData("$rows | & $command @{n='PsaName';e={ 1 }} | Where-Object { $_.Psa^ }")]
    [InlineData("Set-Alias sort Out-String\n$rows | Select-Object @{n='PsaName';e={ 1 }} | sort -Property Psa^")]
    [InlineData(". ./switch-commands.ps1\n$rows | Select-Object @{n='PsaName';e={ 1 }} | Sort-Object -Property Psa^")]
    [InlineData("$rows | Select-Object @{n='PsaName';e={ 1 }} | Sort-Object -InputObject 'not the pipeline row' -Property Psa^")]
    [InlineData("using module './not-loaded.psm1'\n$rows | Select-Object @{n='PsaName';e={ 1 }} | Sort-Object -Property Psa^")]
    [InlineData("[System.Int32, PsaAbsentAssembly]\n$rows | Select-Object @{n='PsaName';e={ 1 }} | Sort-Object -Property Psa^")]
    public void UnverifiedShapesDoNotReachLoadedLookup(string marked)
    {
        var (source, caret) = Unmark(marked);
        Assert.Empty(CalculatedPipelineCompletion.CompleteIfMissing(source, caret, [],
            (_, _) => throw new InvalidOperationException("An unverified pipeline cannot reach loaded lookup."), Token));
    }

    [Fact]
    public async Task CarriesLiteralAndCalculatedFieldsThroughFilterSortAndRowLimitWithoutRunningThePipeline()
    {
        await using var session = new PowerShellSession("projected-pipeline-shape");
        await LoadAsync(session);
        var chain = Producer + "Where-Object -Property 'Psa Invoice Total' -gt 0 | Sort-Object -Property Total -Descending | Select-Object -First 5 | ";
        foreach (var (consumer, replaced, insertion) in new[]
        {
            ("Sort-Object -Property Psa^Typo", "PsaTypo", "'Psa Invoice Total'"),
            ("Group-Object -Property \"Psa Inv^oice typo\"", "\"Psa Invoice typo\"", "'Psa Invoice Total'"),
            ("Where-Object { $_.Psa^Typo -gt 1 }", "PsaTypo", "'Psa Invoice Total'"),
            ("Where-Object -Property ^ -gt 1", "", "'Psa Invoice Total'"),
            ("Select-Object -Property Total,Psa^Typo", "PsaTypo", "'Psa Invoice Total'"),
            ("Where-Object { $_.^ }", "", "'Psa Invoice Total'")
        })
        {
            var (source, caret) = Unmark(chain + consumer);
            var native = NativeRows(session, source, caret);
            Assert.DoesNotContain(native, candidate => candidate.ListItemText == "Psa Invoice Total");
            var matches = await session.CompleteEditorAsync(source, caret, Token);
            Assert.Equal(native.Select(candidate => candidate.CompletionText),
                matches.Where(candidate => candidate.SourceDiskWitness is null).Select(candidate => candidate.CompletionText));
            var item = Assert.Single(matches, candidate => candidate.ListItemText == "Psa Invoice Total");
            if (replaced.Length == 0) Assert.Contains(matches, candidate => candidate.ListItemText == "Total");
            Assert.Equal(insertion, item.CompletionText);
            Assert.Equal(replaced, source.Substring(item.ReplacementIndex, item.ReplacementLength));
            Assert.NotNull(item.SourceDiskWitness);
            Assert.True(await item.SourceDiskWitness.IsCurrentAsync(Token));
        }

        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
        var execution = await session.ExecuteAsync(new ExecutionRequest(chain + "Select-Object -ExpandProperty 'Psa Invoice Total'"), Token);
        var events = new List<SessionEvent>();
        await foreach (var item in execution.ReadAllAsync(Token)) events.Add(item);
        Assert.DoesNotContain(events, item => item is ErrorReceivedEvent);
        Assert.Equal(5, Assert.Single(Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects));
        Assert.Equal(1, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Theory]
    [InlineData("Out-String")]
    [InlineData("Select-Object -ExpandProperty 'Psa Invoice Total'")]
    [InlineData("Select-Object -Property Total")]
    [InlineData("Select-Object -ExcludeProperty 'Psa Invoice Total'")]
    [InlineData("Where-Object -InputObject 'other' -Property Total")]
    [InlineData("Where-Object { $_ = 0; $_ -eq 0 }")]
    [InlineData("Sort-Object -Property { $_.PSObject.Properties.Remove('Psa Invoice Total'); 1 }")]
    public async Task StopsInferringWhenThePipelineReplacesOrMayMutateTheShape(string interveningStage)
    {
        await using var session = new PowerShellSession("projected-pipeline-boundaries");
        await LoadAsync(session);
        var (text, caret) = Unmark(Producer + interveningStage + " | Sort-Object -Property Psa^");
        Assert.Empty(NativeRows(session, text, caret));
        Assert.Empty(await session.CompleteEditorAsync(text, caret, Token));
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [Fact]
    public async Task ANewProjectionEstablishesItsOwnLiteralFieldsAlongsideRowLimits()
    {
        await using var session = new PowerShellSession("reprojected-pipeline-shape");
        await LoadAsync(session);
        var (text, caret) = Unmark(Producer + "Select-Object -First 3 -Property 'Verified label' | Where-Object { $_.Ver^Typo }");
        var result = Assert.Single(await session.CompleteEditorAsync(text, caret, Token));
        Assert.Equal("'Verified label'", result.CompletionText);
        Assert.Equal("VerTypo", text.Substring(result.ReplacementIndex, result.ReplacementLength));
        Assert.Contains("Projected property", result.ToolTip);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [AvaloniaTheory]
    [InlineData("Sort-Object -Property Psa^InvoiceTypo | Out-String")]
    [InlineData("Where-Object { $PSItem.Psa^InvoiceTypo -gt 0 } | Out-String")]
    public Task TabCompletesTheCalculatedNameOnBothSurfaces(string consumer) => AssertBothSurfacesAsync(Producer + consumer,
        consumer.StartsWith("Where-Object", StringComparison.Ordinal) ? "editor-calculated-pipeline-property.png" : null);

    [AvaloniaFact]
    public Task TabCompletesAStoredProjectionOnBothSurfaces() => AssertBothSurfacesAsync("""
        #region @2 Inspect saved invoice totals
        $summary = @(
            $psaPipelineRows |
                psa-select -Property Total, @{ n = 'Psa Invoice Total'; e = { $_.Total } } |
                Sort-Object -Property Total |
                Select-Object -First 4
        )
        $summary[0].Psa^InvoiceTypo
        #endregion
        """, "editor-stored-pipeline-property.png");

    [AvaloniaFact]
    public Task TabCompletesMappedFieldsOnBothSurfaces() => AssertBothSurfacesAsync("""
        #region @3 Build the relay billing records
        $billingRows = @(
            $psaPipelineRows |
                psa-map -Process {
                    [pscustomobject]@{
                        'Psa Billing Total' = $_.Total
                        Band = 'Passed'
                    }
                } |
                Sort-Object -Property Band
        )
        $billingRows[0].Psa^BillingTypo
        #endregion
        """, "editor-pipeline-record-map.png", "PsaBillingTypo", "'Psa Billing Total'");

    private static async Task AssertBothSurfacesAsync(string marked, string? screenshot, string former = "PsaInvoiceTypo",
        string insertion = "'Psa Invoice Total'")
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await LoadAsync(session);
        var (text, caret) = Unmark(marked);
        var start = text.IndexOf(former, StringComparison.Ordinal);
        var expected = text[..start] + insertion + text[(start + former.Length)..];
        var expectedCaret = start + insertion.Length;

        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        document.Text = text;
        document.CaretOffset = caret;
        Assert.True(editorView.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal([insertion], editorView.VisibleCompletionItems);
        if (screenshot is not null)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));
        AcceptTab(shell);
        await UiTestHost.WaitForAsync(() => document.Text == expected);
        Assert.Equal(expectedCaret, editor.CaretOffset);

        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        Assert.True(command.Focus());
        command.Text = text;
        command.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var row = Assert.Single(runspace.CommandSuggestions).Item;
        Assert.Equal(insertion, row.CompletionText);
        Assert.Equal(start, row.ReplacementIndex);
        Assert.Equal(former.Length, row.ReplacementLength);
        AcceptTab(shell);
        await UiTestHost.WaitForAsync(() => command.Text == expected);
        Assert.Equal(expectedCaret, command.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    [AvaloniaFact]
    public async Task AcceptRetiresAStoredProjectionIfTheReceiverAppearsInTheRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await LoadAsync(session);
        var (source, caret) = Unmark("$summary = " + StoredProducer + "\n$summary[0].Psa^Typo");
        var document = Assert.Single(shell.ViewModel.Documents);
        document.Text = source;
        document.CaretOffset = caret;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(editor.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen);
        Assert.Equal("'Psa Invoice Total'", Assert.Single(editor.VisibleCompletionItems));
        session.NativeRunspace.SessionStateProxy.SetVariable("summary", "Live value");
        AcceptTab(shell);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen);
        Assert.Equal(source, document.Text);
        Assert.Equal(caret, document.CaretOffset);
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), row => row.ListItemText == "Psa Invoice Total");
    }

    [AvaloniaFact]
    public async Task AcceptRetiresANowShadowedIntermediateCommandAndLeavesTheDraftUntouched()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await LoadAsync(session);
        using (var engine = System.Management.Automation.PowerShell.Create())
        {
            engine.Runspace = session.NativeRunspace;
            engine.AddScript("Set-Alias psa-filter Where-Object -Scope Global");
            engine.Invoke();
            Assert.False(engine.HadErrors);
        }

        var (source, caret) = Unmark("""
            #region @1 Filter projected invoice totals
            $psaPipelineRows |
                psa-select -Property Total, @{ n = 'Psa Invoice Total'; e = { $_.Total } } |
                psa-filter -Property 'Psa Invoice Total' -gt 0 |
                Sort-Object -Property Psa^Typo
            #endregion
            """);
        var document = Assert.Single(shell.ViewModel.Documents);
        document.Text = source;
        document.CaretOffset = caret;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(editor.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen);
        Assert.Equal("'Psa Invoice Total'", Assert.Single(editor.VisibleCompletionItems));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-multistage-projected-property.png", shell.ContentRoot)));

        using (var engine = System.Management.Automation.PowerShell.Create())
        {
            engine.Runspace = session.NativeRunspace;
            engine.AddScript("Set-Alias psa-filter Out-String -Scope Global");
            engine.Invoke();
            Assert.False(engine.HadErrors);
        }
        AcceptTab(shell);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen);
        Assert.Equal(source, document.Text);
        Assert.Equal(caret, document.CaretOffset);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaProjectionRuns"));
    }

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static CompletionItem[] NativeRows(PowerShellSession session, string source, int caret)
    {
        using var engine = System.Management.Automation.PowerShell.Create();
        engine.Runspace = session.NativeRunspace;
        var result = CommandCompletion.CompleteInput(source, caret, options: null, engine);
        return result.CompletionMatches.Select(item => new CompletionItem(item.CompletionText, item.ListItemText,
            item.ToolTip, result.ReplacementIndex, result.ReplacementLength, (CompletionKind)item.ResultType)).ToArray();
    }

    private static async Task LoadAsync(PowerShellSession session)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(Setup), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
        await session.GetPromptTextAsync(Token);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void RequestCompletion(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

    private static void AcceptTab(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
}
