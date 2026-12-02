using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedEditorCompletionUiTests
{
    private const string Receiver = "$psaPausedValue.";
    private const string Prefix = "In";
    private const string Draft = Receiver + Prefix + " # keep";
    private static readonly int DraftCaret = Receiver.Length + Prefix.Length;
    private const int StopLine = 3;
    private const int UnrelatedLine = 4;
    private const string Leaf = "Invoke-PsaPausedEditorLeaf";
    private const string Caller = "Invoke-PsaPausedEditorCaller";
    private const string AfterStatement = "ran past the stopped statement";
    private const string Source = """
        function Invoke-PsaPausedEditorLeaf($value) {
            $psaPausedValue = $value
            $psaPausedValue.In # keep
            $psaPausedValue.In # not the stopped statement
            'ran past the stopped statement'
        }

        function Invoke-PsaPausedEditorCaller {
            $psaPausedValue = [pscustomobject]@{ InnerCaller = 0 }
            Invoke-PsaPausedEditorLeaf ([pscustomobject]@{ InnerFirst = 1 }) $psaPausedValue.In # caller slot
            Invoke-PsaPausedEditorLeaf ([pscustomobject]@{ InnerSecond = 2 }) $psaPausedValue.In # caller slot
        }

        Invoke-PsaPausedEditorCaller
        """;

    [AvaloniaFact]
    public Task CtrlSpaceAndTabCompleteOnlyTheStoppedMemberAtMinimumSize() => WithStoppedEditorAsync(async ui =>
    {
        var window = ui.Shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(window.MinWidth, window.MinHeight));

        var stop = ui.GetVerifiedStop();
        var frame = ui.Runspace.SelectedCallStackFrame!;
        var transcript = ui.Runspace.ConsoleTranscript;

        // The existing Debug Console path is the control for the same parked SDK and draft.
        Assert.True(ui.Command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ui.CommandPopup.IsOpen);
        var native = Assert.Single(ui.Runspace.CommandSuggestions).Item;
        AssertMember(native, "InnerFirst", Receiver.Length);
        ui.AssertStillParked(stop, frame, transcript);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(ui.CommandPopup.IsOpen);

        var caret = ui.PlaceCaret(StopLine);
        Assert.False(ui.Document.IsDirty);
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen &&
            window.GetVisualDescendants().OfType<CompletionCandidateRow>()
                .Any(row => row.IsEffectivelyVisible && row.Bounds.Height > 0));

        Assert.Equal(native.CompletionText, Assert.Single(ui.View.VisibleCompletionItems));
        var row = UiTestHost.FindRequiredDescendant<CompletionCandidateRow>(window);
        var candidate = Assert.IsType<CompletionSuggestionViewModel>(row.DataContext).Item;
        var index = caret - Prefix.Length;
        AssertMember(candidate, native.CompletionText, index);
        Assert.Equal(Source, ui.Editor.Text);
        Assert.Equal(caret, ui.Editor.CaretOffset);
        Assert.True(ui.Editor.TextArea.IsFocused);
        Assert.False(ui.Document.IsDirty);
        ui.AssertStillParked(stop, frame, transcript);

        var list = UiTestHost.FindRequiredDescendant<CompletionList>(window);
        var origin = list.TranslatePoint(default, window);
        Assert.NotNull(origin);
        var bounds = new Rect(origin.Value, list.Bounds.Size);
        Assert.True(bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= -1 && bounds.Top >= -1 &&
            bounds.Right <= window.ClientSize.Width + 1 && bounds.Bottom <= window.ClientSize.Height + 1,
            $"Completion list {bounds} does not fit the minimum-size client {window.ClientSize}.");
        var screenshot = await UiTestHost.CaptureAsync(window,
            $"paused-editor-completion-minimum-{Guid.NewGuid():N}.png", ui.Shell.ContentRoot);
        Assert.True(new FileInfo(screenshot).Length > 0);
        TestContext.Current.TestOutputHelper?.WriteLine($"Headless screenshot: {screenshot}");

        Press(window, Key.Tab, PhysicalKey.Tab);

        var expected = Source[..index] + native.CompletionText + Source[caret..];
        Assert.Equal(expected, ui.Editor.Text);
        Assert.Equal(expected, ui.Document.Text);
        Assert.Equal(index + native.CompletionText.Length, ui.Editor.CaretOffset);
        Assert.True(ui.Editor.TextArea.IsFocused);
        Assert.True(ui.Document.IsDirty);
        Assert.False(ui.View.IsCompletionWindowOpen);
        Assert.Empty(ui.View.VisibleCompletionItems);
        ui.AssertStillParked(stop, frame, transcript);
        Assert.DoesNotContain(AfterStatement, ui.Runspace.ResultRows);
        await ui.AssertSavedBytesAsync();
    });

    [AvaloniaFact]
    public Task CtrlSpaceCompletesTheCallerAtItsSuspendedInvocation() => WithStoppedEditorAsync(async ui =>
    {
        var stop = ui.GetVerifiedStop();
        var caller = Assert.Single(ui.Runspace.CallStackFrames, frame => frame.FunctionName == Caller);
        var transcript = ui.Runspace.ConsoleTranscript;
        ui.Runspace.SelectedCallStackFrame = caller;
        var line = ui.Editor.Document.GetLineByNumber(caller.FrameInfo.Line);
        var index = ui.Editor.Text.IndexOf(Receiver + Prefix, line.Offset, line.Length, StringComparison.Ordinal);
        Assert.True(index > line.Offset);
        var caret = index + Receiver.Length + Prefix.Length;
        ui.Editor.CaretOffset = caret;
        Assert.True(ui.View.FocusEditor());
        Press(ui.Shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen);
        AssertOpenWith(ui.View, "InnerCaller");
        ui.AssertStillParked(stop, caller, transcript);

        var screenshot = await UiTestHost.CaptureAsync(ui.Shell.Window,
            $"paused-caller-editor-completion-{Guid.NewGuid():N}.png", ui.Shell.ContentRoot);
        Assert.True(new FileInfo(screenshot).Length > 0);
        TestContext.Current.TestOutputHelper?.WriteLine($"Headless screenshot: {screenshot}");

        Press(ui.Shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(Source[..(caret - Prefix.Length)] + "InnerCaller" + Source[caret..], ui.Editor.Text);
        ui.AssertNoPopup();
        ui.AssertStillParked(stop, caller, transcript);
        await ui.AssertSavedBytesAsync();
    });

    [AvaloniaFact]
    public Task RejectsInvalidSourceContextsAndRefreshesAtTheNextInvocation() => WithStoppedEditorAsync(async ui =>
    {
        var first = ui.GetVerifiedStop();
        var active = ui.Runspace.SelectedCallStackFrame!;
        var caller = Assert.Single(ui.Runspace.CallStackFrames, frame => frame.FunctionName == Caller);
        var transcript = ui.Runspace.ConsoleTranscript;

        // This awaitable hook runs the same explicit request as Ctrl+Space. Prove it is live
        // before using its completion to assert an empty result without a timing window.
        ui.PlaceCaret(StopLine);
        await ui.View.ShowCompletionForTestingAsync();
        AssertOpenWith(ui.View, "InnerFirst");

        ui.Runspace.SelectedCallStackFrame = caller;
        ui.AssertNoPopup();
        await AssertRejectedAsync(StopLine, caller);

        ui.Runspace.SelectedCallStackFrame = active;
        Assert.False(ui.Document.IsDirty);
        await AssertRejectedAsync(UnrelatedLine, active);

        ui.PlaceCaret(StopLine);
        await ui.View.ShowCompletionForTestingAsync();
        AssertOpenWith(ui.View, "InnerFirst");
        await ui.Shell.ViewModel.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => ui.Runspace.IsDebuggerStopped &&
            ui.Runspace.CurrentDebuggerStop is { } stop && stop.StopId != first.StopId &&
            ui.Runspace.SelectedCallStackFrame is not null && ui.Document.CurrentExecutionLine == StopLine);

        var second = ui.GetVerifiedStop();
        Assert.NotEqual(first.StopId, second.StopId);
        active = ui.Runspace.SelectedCallStackFrame!;
        Assert.Contains(AfterStatement, ui.Runspace.ResultRows);
        transcript = ui.Runspace.ConsoleTranscript;
        ui.AssertNoPopup();
        ui.PlaceCaret(StopLine);
        Press(ui.Shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen);
        AssertOpenWith(ui.View, "InnerSecond");
        ui.AssertStillParked(second, active, transcript);

        // Change bytes below the stopped line, so path, line and member prefix still match.
        ui.Editor.Document.Insert(ui.Editor.Document.TextLength, "\n# unsaved edit\n");
        Assert.True(ui.Document.IsDirty);
        Assert.Equal(StopLine, ui.Document.CurrentExecutionLine);
        ui.AssertNoPopup();
        await AssertRejectedAsync(StopLine, active);
        await ui.AssertSavedBytesAsync();

        async Task AssertRejectedAsync(int line, DebuggerCallStackFrameViewModel frame)
        {
            var stop = Assert.IsType<DebugStopInfo>(ui.Runspace.CurrentDebuggerStop);
            var caret = ui.PlaceCaret(line);
            var text = ui.Editor.Text;
            await ui.View.ShowCompletionForTestingAsync();
            ui.AssertNoPopup();
            Assert.Equal(text, ui.Editor.Text);
            Assert.Equal(caret, ui.Editor.CaretOffset);
            ui.AssertStillParked(stop, frame, transcript);
        }
    });

    [AvaloniaFact]
    public async Task EscapeInterruptsAPausedEditorCompleterAndTheNextRequestCanInsert()
    {
        using var gate = new PausedCompletionGate();
        var token = TestContext.Current.CancellationToken;
        await WithStoppedEditorAsync(async ui =>
        {
            var stop = ui.GetVerifiedStop();
            var caret = ui.PlaceCaret(StopLine);
            Press(ui.Shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            try
            {
                await gate.WaitUntilEnteredAsync(token).WaitAsync(TimeSpan.FromSeconds(5), token);
                Press(ui.Shell.Window, Key.Escape, PhysicalKey.Escape);
                var probe = await ui.Runspace.Session.ExecuteDebuggerCommandAsync("$psaPausedValue.InnerFirst", cancellationToken: token)
                    .WaitAsync(TimeSpan.FromSeconds(4), token);
                Assert.Equal(1, Assert.Single(probe.OutputObjects));
                Assert.False(gate.ReturnedNormally);
                ui.AssertNoPopup();
                Assert.Same(stop, ui.Runspace.CurrentDebuggerStop);
                Assert.Equal(Source, ui.Editor.Text);
                Assert.Equal(caret, ui.Editor.CaretOffset);
                Assert.True(ui.Editor.TextArea.IsFocused);
            }
            finally
            {
                gate.Release();
            }

            Press(ui.Shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen);
            AssertOpenWith(ui.View, "InnerFirst");
            var screenshot = await UiTestHost.CaptureAsync(ui.Shell.Window,
                "paused-editor-completion-after-cancel.png", ui.Shell.ContentRoot);
            Assert.True(new FileInfo(screenshot).Length > 0);
            Press(ui.Shell.Window, Key.Tab, PhysicalKey.Tab);
            Assert.Same(stop, ui.Runspace.CurrentDebuggerStop);
            Assert.Equal(Source[..(caret - Prefix.Length)] + "InnerFirst" + Source[caret..], ui.Editor.Text);
        }, async (vm, runspace) =>
        {
            runspace.CommandText = $$"""
                function global:TabExpansion2 {
                    param([string]$InputScript, [int]$CursorColumn)
                    if ($InputScript -cne '$psaPausedValue.In') { return }
                    {{gate.WaitScript}}
                    $items = [Collections.ObjectModel.Collection[System.Management.Automation.CompletionResult]]::new()
                    $items.Add([System.Management.Automation.CompletionResult]::new('InnerFirst', 'InnerFirst', 'Property', 'int InnerFirst=1'))
                    [System.Management.Automation.CommandCompletion]::new($items, -1, ($CursorColumn - 2), 2)
                }
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        });
    }

    [AvaloniaFact]
    public async Task FrameRoundTripRetiresAnInFlightPausedSourceReply()
    {
        using var barrier = new PipelineTestBarrier();
        var cancellationToken = TestContext.Current.CancellationToken;
        await WithStoppedEditorAsync(async ui =>
        {
            var stop = ui.GetVerifiedStop();
            var active = ui.Runspace.SelectedCallStackFrame!;
            var caller = Assert.Single(ui.Runspace.CallStackFrames, frame => frame.FunctionName == Caller);
            var transcript = ui.Runspace.ConsoleTranscript;
            var caret = ui.PlaceCaret(StopLine);
            var pending = ui.View.ShowCompletionForTestingAsync();
            try
            {
                await barrier.WaitUntilReachedAsync(cancellationToken);
                Assert.False(pending.IsCompleted);
                ui.Runspace.SelectedCallStackFrame = caller;
                ui.Runspace.SelectedCallStackFrame = active;
                // Frame navigation intentionally reveals the stopped statement at its start.
                Assert.Equal(caret, ui.PlaceCaret(StopLine));
                await pending.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                ui.AssertNoPopup();
                Assert.Equal(caret, ui.Editor.CaretOffset);
                Assert.Equal(Source, ui.Editor.Text);
                ui.AssertStillParked(stop, active, transcript);
            }
            finally
            {
                barrier.Release();
            }

            // A genuinely new request in the same frame still works after the old hook exits.
            await ui.View.ShowCompletionForTestingAsync().WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            AssertOpenWith(ui.View, "InnerFirst");
            ui.AssertStillParked(stop, active, transcript);
            await ui.AssertSavedBytesAsync();
        }, async (vm, runspace) =>
        {
            runspace.CommandText = $$"""
                function global:TabExpansion2 {
                    param([string]$InputScript, [int]$CursorColumn)
                    if ($InputScript -cne '$psaPausedValue.In') { return }
                    {{barrier.WaitScript}}
                    $rows = [Collections.ObjectModel.Collection[System.Management.Automation.CompletionResult]]::new()
                    $rows.Add([System.Management.Automation.CompletionResult]::new('InnerFirst', 'InnerFirst', 'Property', 'int InnerFirst=1'))
                    [System.Management.Automation.CommandCompletion]::new($rows, -1, ($CursorColumn - 2), 2)
                }
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        });
    }

    [AvaloniaFact]
    public async Task MethodCompletionReusesTheSourceCallAndKeepsItsArguments()
    {
        const string statement = "$psaPausedValue.Sub(1) # keep";
        const string expected = "$psaPausedValue.Substring(1) # keep";
        var methodSource = Source
            .Replace("$psaPausedValue = $value", "$psaPausedValue = 'abcdef'", StringComparison.Ordinal)
            .Replace(Draft, statement, StringComparison.Ordinal);
        await WithStoppedEditorAsync(async ui =>
        {
            var stop = Assert.IsType<DebugStopInfo>(ui.Runspace.CurrentDebuggerStop);
            var frame = Assert.IsType<DebuggerCallStackFrameViewModel>(ui.Runspace.SelectedCallStackFrame);
            var transcript = ui.Runspace.ConsoleTranscript;
            var start = ui.Editor.Text.IndexOf(statement, StringComparison.Ordinal);
            Assert.True(start > 0);
            Assert.Equal(methodSource, frame.FrameInfo.DataTips?.SourceText);
            ui.Editor.CaretOffset = start + Receiver.Length + "Sub".Length;
            Assert.True(ui.View.FocusEditor());
            Press(ui.Shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen);
            AssertOpenWith(ui.View, "Substring(");

            Press(ui.Shell.Window, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(methodSource.Replace(statement, expected, StringComparison.Ordinal), ui.Editor.Text);
            Assert.Equal(start + Receiver.Length + "Substring(".Length, ui.Editor.CaretOffset);
            Assert.True(ui.Document.IsDirty);
            ui.AssertNoPopup();
            ui.AssertStillParked(stop, frame, transcript);
            await ui.AssertSavedBytesAsync();
        }, source: methodSource);
    }

    private static async Task WithStoppedEditorAsync(Func<StoppedEditor, Task> test,
        Func<MainWindowViewModel, RunspaceTabViewModel, Task>? prepare = null, string source = Source)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-paused-editor-completion-");
        try
        {
            var path = Path.Combine(directory.FullName, "paused-editor.ps1");
            await File.WriteAllTextAsync(path, source, token);
            var bytes = await File.ReadAllBytesAsync(path, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: directory.FullName);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            Assert.IsType<PowerShellSession>(runspace.Session);
            if (prepare is not null)
            {
                await prepare(vm, runspace);
            }
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            Assert.False(document.IsDirty);
            document.CaretLine = StopLine;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(StopLine));
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is not null &&
                document.CurrentExecutionLine == StopLine);

            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
            var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var commandPopup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            command.Text = Draft;
            command.CaretIndex = DraftCaret;
            Assert.Equal(source, editor.Text);
            await test(new(shell, runspace, document, view, editor, command, commandPopup, path, bytes));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void AssertMember(CompletionItem item, string name, int index)
    {
        Assert.Equal(name, item.CompletionText);
        Assert.Equal(CompletionKind.Property, item.Kind);
        Assert.Equal(index, item.ReplacementIndex);
        Assert.Equal(Prefix.Length, item.ReplacementLength);
    }

    private static void AssertOpenWith(DocumentEditorView view, string member)
    {
        Assert.True(view.IsCompletionWindowOpen, $"Expected a paused source popup with {member}.");
        Assert.Equal(member, Assert.Single(view.VisibleCompletionItems));
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private sealed record StoppedEditor(UiShellHandle Shell, RunspaceTabViewModel Runspace, DocumentTabViewModel Document,
        DocumentEditorView View, TextEditor Editor, TextBox Command, Popup CommandPopup, string Path, byte[] SavedBytes)
    {
        public DebugStopInfo GetVerifiedStop()
        {
            var stop = Assert.IsType<DebugStopInfo>(Runspace.CurrentDebuggerStop);
            var frame = Assert.IsType<DebuggerCallStackFrameViewModel>(Runspace.SelectedCallStackFrame);
            Assert.Same(Document, Shell.ViewModel.SelectedDocument);
            Assert.Equal(Path, Document.SourcePath);
            Assert.Equal(Path, stop.ScriptPath);
            Assert.Equal(StopLine, stop.Line);
            Assert.True(stop.StopId > 0);
            Assert.False(stop.IsAttachedRunspace);
            Assert.False(stop.WasOwnedScriptBreakpoint);
            Assert.Equal(0, stop.ActiveFrameIndex);
            Assert.Equal(stop.ActiveFrameIndex, frame.Index);
            Assert.Equal(Leaf, frame.FunctionName);
            Assert.True(frame.FrameInfo.HasVerifiedLocalScope);
            Assert.Equal(Source, frame.FrameInfo.DataTips?.SourceText);
            return stop;
        }

        public int PlaceCaret(int lineNumber)
        {
            var line = Editor.Document.GetLineByNumber(lineNumber);
            var text = Editor.Document.GetText(line.Offset, line.Length);
            Assert.StartsWith("    " + Receiver + Prefix + " #", text, StringComparison.Ordinal);
            Editor.CaretOffset = line.Offset + 4 + DraftCaret;
            Assert.True(View.FocusEditor());
            Assert.True(Editor.TextArea.IsFocused);
            return Editor.CaretOffset;
        }

        public void AssertNoPopup()
        {
            Assert.False(View.IsCompletionWindowOpen);
            Assert.Empty(View.VisibleCompletionItems);
        }

        public void AssertStillParked(DebugStopInfo stop, DebuggerCallStackFrameViewModel frame, string transcript)
        {
            Assert.True(Runspace.IsBusy);
            Assert.True(Runspace.IsDebuggerStopped);
            Assert.Same(stop, Runspace.CurrentDebuggerStop);
            Assert.Same(frame, Runspace.SelectedCallStackFrame);
            Assert.Equal(transcript, Runspace.ConsoleTranscript);
            Assert.Equal(Draft, Runspace.CommandText);
            Assert.Equal(Draft, Command.Text);
            Assert.Equal(DraftCaret, Runspace.CommandCaretIndex);
            Assert.Equal(DraftCaret, Command.CaretIndex);
        }

        public async Task AssertSavedBytesAsync() =>
            Assert.Equal(SavedBytes, await File.ReadAllBytesAsync(Path, TestContext.Current.CancellationToken));
    }
}
