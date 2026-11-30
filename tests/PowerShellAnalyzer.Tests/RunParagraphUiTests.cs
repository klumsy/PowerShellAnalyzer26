using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RunParagraphUiTests
{
    [AvaloniaTheory]
    [InlineData("function begin { 'intended invocation' }", false)]
    [InlineData("function begin { 'intended invocation' }", true)]
    [InlineData("function Get-Intended { 'intended invocation' }; Set-Alias begin Get-Intended; Set-Alias Invoke-Command Write-Output", false)]
    public async Task F6PreservesAnOrdinaryCommandNamedBeginAndRecordsTheLiteralParagraph(string setup, bool parsed)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var document = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        const string call = "begin { 'unexpected body' }";
        document.Text = setup + "\n\n" + call;
        if (parsed) await vm.ParseDocumentCommand.ExecuteAsync(null);
        document.CaretLine = 1;
        await vm.RunParagraphCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LastExecutionScriptText == setup);

        document.CaretLine = 3;
        await vm.RunParagraphCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        Assert.Equal("intended invocation", Assert.Single(runspace.ResultRows)?.ToString());
        Assert.Equal(call, runspace.LastExecutionScriptText);
        Assert.Contains(runspace.TranscriptBlocks, block => block.CommandText == call);

        runspace.CommandText = "(Get-History | Select-Object -Last 1).CommandLine";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal(call, Assert.Single(runspace.ResultRows)?.ToString());
    }

    [AvaloniaTheory]
    [InlineData("[CmdletBinding()]\n\nparam()\nprocess { [bool]$PSCmdlet }", 4, "True")]
    [InlineData("[CmdletBinding()]\n\nparam()\nprocess { [bool]$PSCmdlet }", 1, "True")]
    [InlineData("[CmdletBinding()]\n\nparam()\nprocess { [bool]$PSCmdlet }", 2, "True")]
    [InlineData("begin { 'named begin' }", 1, "named begin")]
    [InlineData("using namespace System.Text\n[StringBuilder]::new('usable namespace').ToString()", 2, "usable namespace")]
    public async Task F6PreservesDeclarationContextInTheRealRunspace(string source, int line, string expected)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var document = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        document.Text = source;
        document.CaretLine = line;
        await vm.RunParagraphCommand.ExecuteAsync(null);
        Assert.Equal(source, runspace.LastExecutionScriptText);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal(expected, Assert.Single(runspace.ResultRows)?.ToString());
    }

    [AvaloniaFact]
    public async Task F6RejectsTheBrokenStatementButRunsItsRecoveredIndependentSibling()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var document = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        document.Text = "if ($true\n\n'available sibling'";
        document.CaretLine = 1;
        await vm.RunParagraphCommand.ExecuteAsync(null);
        Assert.True(string.IsNullOrEmpty(runspace.LastExecutionScriptText));
        Assert.StartsWith("This paragraph contains a PowerShell parse issue", vm.StatusText);

        document.CaretLine = 3;
        await vm.RunParagraphCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        Assert.Equal("available sibling", Assert.Single(runspace.ResultRows)?.ToString());
    }

    [AvaloniaFact]
    public async Task F6DoesNotResetThePreviousPipelineStatusOrLoseItsRunspaceAssignment()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var document = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        document.Text = "$psaParagraphValue = 'still available'; Write-Error 'expected error'\n\n$?; $psaParagraphValue";
        document.CaretLine = 1;
        await vm.RunParagraphCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("expected error", StringComparison.Ordinal));

        document.CaretLine = 3;
        await vm.RunParagraphCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2);
        Assert.Equal(new[] { "False", "still available" }, runspace.ResultRows.Select(row => row?.ToString()));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F6KeepsAnEnclosingStatementWholeAcrossBlankLines(bool parsed)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var runspace = Assert.Single(vm.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        shell.Window.Width = 1000;
        shell.Window.Height = 740;
        editor.Text = """
            'outside first'

            foreach ($site in @('North', 'South')) {
                $sample = $site.ToUpperInvariant()

                "$sample calibration"
            }

            'outside last'
            """;
        editor.CaretOffset = editor.Text.IndexOf("\"$sample", StringComparison.Ordinal);
        if (parsed) await vm.ParseDocumentCommand.ExecuteAsync(null);
        Assert.True(view.FocusEditor());
        shell.Window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
        var submitted = Assert.IsAssignableFrom<Task>(shell.ViewModel.RunParagraphCommand.ExecutionTask);
        await submitted.WaitAsync(TestContext.Current.CancellationToken);
        Assert.StartsWith("foreach ($site", runspace.LastExecutionScriptText);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count > 0);
        Assert.Equal(new[] { "NORTH calibration", "SOUTH calibration" }, runspace.ResultRows.Select(row => row?.ToString()));
        if (parsed) Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "run-paragraph-complete-statement.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task F6OnAnExternalBlankSeparatorDoesNotRunEitherParagraph()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        editor.Text = "'outside first'\n \t\n'outside last'";
        editor.CaretOffset = editor.Text.IndexOf('\n') + 1;
        Assert.True(view.FocusEditor());
        shell.Window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
        var submitted = Assert.IsAssignableFrom<Task>(shell.ViewModel.RunParagraphCommand.ExecutionTask);
        await submitted.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(string.IsNullOrEmpty(runspace.LastExecutionScriptText), runspace.LastExecutionScriptText);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task PendingParagraphDoesNotReplaceANewerRegionOnTheSameDraft()
    {
        var resolver = new ControlledParagraphResolver();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IParagraphExecutionService>(resolver));
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var runspace = Assert.Single(vm.Runspaces);
        Assert.Single(vm.Documents).Text = "'old paragraph'\n\n#region @2\n'new region'\n#endregion";
        var paragraph = vm.RunParagraphCommand.ExecuteAsync(null);
        try
        {
            await resolver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.RunRegion2Command.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        }
        finally
        {
            resolver.Release.TrySetResult();
            await paragraph;
        }

        Assert.Equal("new region", Assert.Single(runspace.ResultRows)?.ToString());
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.CommandText.Contains("old paragraph", StringComparison.Ordinal));
    }

    private sealed class ControlledParagraphResolver : IParagraphExecutionService
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ParagraphResolution> ResolveAsync(string source, int caretLine, ScriptParagraphLayout? currentLayout,
            CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await new ParagraphExecutionService().ResolveAsync(source, caretLine, currentLayout, cancellationToken);
        }
    }
}
