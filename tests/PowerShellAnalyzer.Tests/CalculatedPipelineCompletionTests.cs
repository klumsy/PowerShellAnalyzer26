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
        """;

    private const string Producer = """
        $psaPipelineRows | psa-select -Property Total, @{ n='Psa Invoice Total'; e={ $global:psaProjectionRuns++; $_.Total } } |
        """ + " ";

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
        Assert.Equal(result, Assert.Single(await session.CompleteEditorAsync(text, caret, Token)));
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
    [InlineData("$rows | Select-Object @{n='PsaName';e={ 1 }} | Out-String | Sort-Object -Property Psa^")]
    [InlineData("$rows | Select-Object @{n='PsaName';e={ 1 }} | Where-Object { $_ = 1; $_.Psa^ }")]
    [InlineData("$rows | Select-Object @{n='PsaName';e={ 1 }} | Where-Object { & { $_.Psa^ } }")]
    [InlineData("$rows | & $command @{n='PsaName';e={ 1 }} | Where-Object { $_.Psa^ }")]
    [InlineData("using module './not-loaded.psm1'\n$rows | Select-Object @{n='PsaName';e={ 1 }} | Sort-Object -Property Psa^")]
    [InlineData("[System.Int32, PsaAbsentAssembly]\n$rows | Select-Object @{n='PsaName';e={ 1 }} | Sort-Object -Property Psa^")]
    public void UnverifiedShapesDoNotReachLoadedLookup(string marked)
    {
        var (source, caret) = Unmark(marked);
        Assert.Empty(CalculatedPipelineCompletion.CompleteIfMissing(source, caret, [],
            (_, _) => throw new InvalidOperationException("An unverified pipeline cannot reach loaded lookup."), Token));
    }

    [AvaloniaTheory]
    [InlineData("Sort-Object -Property Psa^InvoiceTypo | Out-String")]
    [InlineData("Where-Object { $PSItem.Psa^InvoiceTypo -gt 0 } | Out-String")]
    public async Task TabCompletesTheCalculatedNameOnBothSurfaces(string consumer)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await LoadAsync(session);
        var (text, caret) = Unmark(Producer + consumer);
        var start = text.IndexOf("PsaInvoiceTypo", StringComparison.Ordinal);
        const string insertion = "'Psa Invoice Total'";
        var expected = text[..start] + insertion + text[(start + "PsaInvoiceTypo".Length)..];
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
        if (consumer.StartsWith("Where-Object", StringComparison.Ordinal))
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-calculated-pipeline-property.png", shell.ContentRoot)));
        }
        AcceptTab(shell);
        Assert.Equal(expected, document.Text);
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
        Assert.Equal("PsaInvoiceTypo".Length, row.ReplacementLength);
        AcceptTab(shell);
        Assert.Equal(expected, command.Text);
        Assert.Equal(expectedCaret, command.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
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
