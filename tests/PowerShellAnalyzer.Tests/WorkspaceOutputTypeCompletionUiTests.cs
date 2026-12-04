using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceOutputTypeCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData("nested")]
    [InlineData("conditional")]
    [InlineData("foreach")]
    [InlineData("switch")]
    [InlineData("try-catch")]
    public async Task NestedSourceFieldsCompleteByKeyboardAndRejectAChangedModuleBeforeInserting(string scenario)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var producer = scenario switch
        {
            "conditional" => SourceRecordOutputCompletionTests.ConditionalProducer,
            "switch" => SourceRecordOutputCompletionTests.SwitchProducer,
            "try-catch" => ExceptionRecordCompletionTests.WorkspaceProducer,
            _ => SourceRecordOutputCompletionTests.NestedProducer
        };
        await File.WriteAllTextAsync(files.ModulePath, producer, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1180;
        window.Height = 750;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var document = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var prefix = scenario switch
        {
            "conditional" => """
            Import-Module -Name "$PSScriptRoot/Route.psm1"
            $report = Get-PsaBranchReading -Band Harbor
            """ + "\n\n$report.Survey.Metrics[0].",
            "foreach" => """
            Import-Module -Name "$PSScriptRoot/Route.psm1"

            $readings = @(Get-PsaRelaySurvey | Sort-Object -Property Zone)
            foreach ($reading in $readings) {
                if ($reading.Survey.Readings[0].
            """,
            "switch" => """
            Import-Module -Name "$PSScriptRoot/Route.psm1"
            Get-PsaSwitchReading -Band Ignore,Harbor,Ridge |
                Where-Object { $_.Survey.Metrics[0].
            """,
            "try-catch" => """
            Import-Module -Name "$PSScriptRoot/Route.psm1"
            $report = Get-PsaRecoveryReading -Sample offline
            """ + "\n\n$report.Reading.",
            _ => """
            Import-Module -Name "$PSScriptRoot/Route.psm1"
            $report = Get-PsaRelaySurvey | Sort-Object -Property Zone
            """ + "\n\n$report[0].Survey.Readings[1]."
        };
        var suffix = scenario switch
        {
            "foreach" => " -ge 30) { $reading.Zone } # keep the filter\n}",
            "switch" => " -ge 30 } # keep the filter",
            _ => " # preserve this comment"
        };
        var draft = prefix + "SigTypo" + suffix;
        SetDraft();
        await CompleteAsync("SignalDb");
        var screenshot = $"{scenario}-record-source-intellisense.png";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, screenshot, shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix + "SignalDb" + suffix);
        Assert.Equal(prefix.Length + "SignalDb".Length, document.CaretOffset);

        SetDraft();
        await CompleteAsync("SignalDb");
        await File.WriteAllTextAsync(files.ModulePath, producer.Replace("SignalDb", "SignalLevelDb", StringComparison.Ordinal), token);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        Assert.Equal(draft, document.Text);
        await CompleteAsync("SignalLevelDb");
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix + "SignalLevelDb" + suffix);
        Assert.DoesNotContain(vm.Documents, open => open.SourcePath == files.ModulePath);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        void SetDraft()
        {
            document.Text = draft;
            document.CaretOffset = prefix.Length + 3;
            Assert.True(view.FocusEditor());
        }

        async Task CompleteAsync(string expected)
        {
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains(expected) &&
                window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
            Assert.Equal(expected, Assert.Single(view.VisibleCompletionItems));
            var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
            Assert.Contains("Source record output: Route.psm1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task MultilineReplCompletesTheDraftSwitchOutputWithoutDefiningOrCallingItsFunction()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = owner.SelectedRunspace!;
        var prefix = SourceRecordOutputCompletionTests.SwitchProducer + "\n\n" +
            "Get-PsaSwitchReading -Band Harbor | Where-Object { $_.Survey.Metrics[0].";
        const string suffix = " -ge 30 } # keep this";
        command.Text = prefix + suffix;
        command.CaretIndex = prefix.Length;
        Assert.True(command.Focus());
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row =>
            row.Item.CompletionText == "SignalDb" && SourceRecordOutputCompletionTests.IsRecord(row.Item)));
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "SignalDb" + suffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorAndReplCompleteInlineAssignmentsByKeyboardWithoutExecutingEitherOne(bool recovery)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1340;
        window.Height = 850;
        var document = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var field = recovery ? "Reading" : "Survey";
        var editorPrefix = (recovery ? ExceptionRecordCompletionTests.DraftAssignment :
            ConditionalAssignmentCompletionTests.IfAssignment) + $"\n\n$report.{field}.";
        const string editorSuffix = " # shared by both branches";
        document.Text = editorPrefix + "SigTypo" + editorSuffix;
        document.CaretOffset = editorPrefix.Length + 3;
        Assert.True(editor.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.VisibleCompletionItems.Contains("SignalDb") &&
            window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Contains(recovery ? "draft try/catch assignment" : "draft conditional assignment",
            UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window).FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, recovery ? "try-catch-assignment-intellisense.png" :
            "conditional-assignment-intellisense.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == editorPrefix + "SignalDb" + editorSuffix);

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var runspace = vm.SelectedRunspace!;
        var replPrefix = (recovery ? ExceptionRecordCompletionTests.DraftAssignment :
            ConditionalAssignmentCompletionTests.SwitchAssignment) + $"\n\n$report | Where-Object {{ $_.{field}.";
        const string replSuffix = " -ge 30 } # keep the filter";
        command.Text = replPrefix + replSuffix;
        command.CaretIndex = replPrefix.Length;
        Assert.True(command.Focus());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row =>
            row.Item.CompletionText == "SignalDb" && SourceRecordOutputCompletionTests.IsRecord(row.Item)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == replPrefix + "SignalDb" + replSuffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task CompanionOutputRepairsTheExactPropertyAndRetiresWhenTheTargetDraftChanges()
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.Target, CompanionOutputCompletionTests.Producer, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.Target, token);
        var dependency = vm.SelectedDocument!;
        await vm.OpenDocumentFromPathAsync(files.Caller, token);
        var caller = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = WorkspaceScriptInvocationTests.Call + " -Station 'North' |\n    Select-Object -Property Name,";
        const string suffix = " # preserve this";
        const string draft = prefix + "ExtTypo" + suffix;
        window.Width = 1200;
        window.Height = 770;
        SetDraft();
        await CompleteAsync();
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Declared output: jobs/Route plan.ps1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "companion-output-completion.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == prefix + "Extension" + suffix);
        Assert.Equal(prefix.Length + "Extension".Length, caller.CaretOffset);
        Assert.False(File.Exists(files.ExecutionMarker));

        SetDraft();
        await CompleteAsync();
        dependency.Text = "[OutputType([datetime])]\nparam()\nthrow 'Do not run'";
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        Assert.Equal(draft, caller.Text);
        caller.Text = prefix + "DayTypo" + suffix;
        caller.CaretOffset = prefix.Length + 3;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Day"));
        Assert.DoesNotContain("Extension", view.VisibleCompletionItems);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == prefix + "Day" + suffix);
        Assert.Equal(CompanionOutputCompletionTests.Producer, await File.ReadAllTextAsync(files.Target, token));
        Assert.False(File.Exists(files.ExecutionMarker));

        void SetDraft()
        {
            caller.Text = draft;
            caller.CaretOffset = prefix.Length + 3;
            Assert.True(view.FocusEditor());
        }

        async Task CompleteAsync()
        {
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Extension") &&
                window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task UnsavedDeclaredOutputCompletesInTheEditorAndRejectsAReboundProducerOnTab()
    {
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var document = vm.SelectedDocument!;
        var runspace = vm.SelectedRunspace!;
        Assert.Null(document.SourcePath);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        window.Width = 1000;
        window.Height = 700;
        const string prefix = WorkspaceOutputTypeCompletionTests.Definition +
            "\n\nGet-PsaRouteStatus | Select-Object -Property Name,";
        const string suffix = " # preserve this";
        const string draft = prefix + "ExtTypo" + suffix;
        Assert.Empty(await runspace.Session.CompleteAsync(draft, prefix.Length + 3, token));
        SetDraft();
        await CompleteAsync();
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Declared output: Get-PsaRouteStatus in this draft", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "draft-output-type-completion.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix + "Extension" + suffix);
        Assert.Equal(prefix.Length + "Extension".Length, document.CaretOffset);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        SetDraft();
        await CompleteAsync();
        var events = await runspace.Session.ExecuteAsync(new ExecutionRequest(
            "function Get-PsaRouteStatus {}"), token);
        await foreach (var item in events.ReadAllAsync(token)) Assert.IsNotType<ErrorReceivedEvent>(item);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        Assert.Equal(draft, document.Text);

        void SetDraft()
        {
            document.Text = draft;
            document.CaretOffset = prefix.Length + 3;
            Assert.True(view.FocusEditor());
        }

        async Task CompleteAsync()
        {
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Extension") &&
                window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task PipelineCompletionUsesAnUnopenedModuleAndTabRechecksItBeforeEditing()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.ModulePath, WorkspaceOutputTypeCompletionTests.Definition, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1120;
        window.Height = 770;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var document = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = WorkspaceOutputTypeCompletionTests.Import + "Get-PsaRouteStatus | Select-Object -Property Name,";
        const string suffix = " # preserve this";
        const string draft = prefix + "ExtTypo" + suffix;
        document.Text = draft;
        document.CaretOffset = prefix.Length + 3;
        Assert.True(view.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Extension") &&
            window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal("Extension", Assert.Single(view.VisibleCompletionItems));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Declared output: Route.psm1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-output-type-completion.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix + "Extension" + suffix);
        Assert.DoesNotContain(vm.Documents, open => open.SourcePath == files.ModulePath);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        document.Text = draft;
        document.CaretOffset = prefix.Length + 3;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Extension"));
        await File.WriteAllTextAsync(files.ModulePath, WorkspaceOutputTypeCompletionTests.Definition.Replace(
            "System.IO.FileInfo", "System.DateTime", StringComparison.Ordinal), token);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        Assert.Equal(draft, document.Text);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
