using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedEditorMemberOverlayUiTests
{
    private const int StopLine = 3;
    private const string Leaf = "Invoke-PsaPausedOverlayLeaf";
    private const string Receiver = "$psaOverlayValue.";
    private const string SavedPrefix = "In";
    private const string DirtyPrefix = "InnerO";
    private const string Member = "InnerOverlay";
    private const string Comment = "  # keep exactly: $value; .In";
    private const string EarlierCode = "$psaOverlayValue = $value";
    private const string LaterCode = "Write-Output 'after the overlay stop'";
    private const string ConsoleDraft = "Write-Output 'unsubmitted overlay draft'";
    private const int ConsoleCaret = 14;
    private const string ArraySetup = "$rows = [object[]]@([pscustomobject]@{ InnerFirst = 1 }, " +
        "[pscustomobject]@{ InnerLast = 2 }); $matrix = [object[]]@($null); $matrix[0] = $rows";
    private const string ChainSetup = "$station = [pscustomobject]@{ Status = [pscustomobject]@{ InnerStatus = 1 }; " +
        "'Work area' = [pscustomobject]@{ Rows = [object[]]@([pscustomobject]@{ InnerFirst = 2 }, " +
        "[pscustomobject]@{ InnerLast = 3 }) } }";
    private const string MapSetup = "$config = @{ Report = [pscustomobject]@{ DisplayName = 'Disk' } }; " +
        "$ordered = [ordered]@{ 'Team''s report' = @{ Rows = [object[]]@([pscustomobject]@{ InnerLast = 5 }) } }";
    private const string Source = $$"""
        function {{Leaf}}($value) {
            {{EarlierCode}}
            {{Receiver}}{{SavedPrefix}}{{Comment}}
            {{LaterCode}}
        }

        {{Leaf}} ([pscustomobject]@{ {{Member}} = 42 })
        """;

    [AvaloniaTheory]
    [InlineData(DirtyPrefix, Receiver)]
    [InlineData("", Receiver)]
    [InlineData(DirtyPrefix, "${psaOverlayValue}.")]
    [InlineData("", "${psaOverlayValue}?.")]
    [InlineData(DirtyPrefix, "$local:psaOverlayValue.")]
    [InlineData(DirtyPrefix, "${psa-overlay-value}.")]
    [InlineData("", "${psa overlay value}?.")]
    [InlineData(DirtyPrefix, "${local:psa.overlay-value}?.")]
    public Task CtrlSpaceAndTabCompleteOnlyTheDirtyMember(string prefix, string receiver) => WithStoppedEditorAsync(async ui =>
    {
        var window = ui.Shell.Window;
        var start = ui.PlaceMemberCaret(SavedPrefix);
        ui.Editor.Select(start, SavedPrefix.Length);
        if (prefix.Length == 0)
        {
            Press(window, Key.Back, PhysicalKey.Backspace);
        }
        else
        {
            window.KeyTextInput(prefix);
        }

        var draft = SourceWithMember(prefix, receiver);
        var caret = start + prefix.Length;
        ui.AssertEditorState(draft, caret, dirty: true);
        Assert.True(ui.Editor.TextArea.Selection.IsEmpty);

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen &&
            window.GetVisualDescendants().OfType<CompletionCandidateDetails>()
                .Any(details => details.IsEffectivelyVisible && details.Bounds.Height > 0));

        if (prefix.Length != 0)
        {
            Assert.Equal(Member, Assert.Single(ui.View.VisibleCompletionItems));
        }
        else
        {
            // The SDK also offers methods for a bare dot. Select the fixture property by keyboard.
            var index = Array.IndexOf(ui.View.VisibleCompletionItems.ToArray(), Member);
            Assert.True(index >= 0, $"Expected {Member} at the empty member slot.");
            for (var i = 0; i < index; i++)
            {
                Press(window, Key.Down, PhysicalKey.ArrowDown);
            }
        }

        var selected = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        var item = Assert.IsType<CompletionSuggestionViewModel>(selected.DataContext).Item;
        Assert.Equal(Member, item.CompletionText);
        Assert.Equal(CompletionKind.Property, item.Kind);
        Assert.Equal(start, item.ReplacementIndex);
        Assert.Equal(prefix.Length, item.ReplacementLength);
        ui.AssertEditorState(draft, caret, dirty: true);
        ui.AssertStillParked();

        if (prefix.Length != 0)
        {
            var screenshot = await UiTestHost.CaptureAsync(window,
                $"paused-editor-member-overlay-dirty-{Guid.NewGuid():N}.png", ui.Shell.ContentRoot);
            Assert.True(new FileInfo(screenshot).Length > 0);
            TestContext.Current.TestOutputHelper?.WriteLine($"Headless screenshot: {screenshot}");
        }

        Press(window, Key.Tab, PhysicalKey.Tab);

        ui.AssertNoPopup();
        ui.AssertEditorState(SourceWithMember(Member, receiver), start + Member.Length, dirty: true);
        ui.AssertStillParked();
        await ui.AssertSavedBytesAsync();
        if (receiver == "${local:psa.overlay-value}?." &&
            Environment.GetEnvironmentVariable("PSA_PAUSED_LITERAL_ARTIFACT_ROOT") is { Length: > 0 } artifactRoot)
        {
            await UiTestHost.CaptureAsync(window, "paused-braced-literal-accepted.png", artifactRoot);
        }
    }, receiver);

    [AvaloniaTheory]
    [InlineData("[System.DayOfWeek]::", "Friday", "Fri", "", CompletionKind.Property)]
    [InlineData("[System.Console]::", "CancelKeyPress", "CancelKeyP", "", CompletionKind.Property)]
    [InlineData("[string]::", "Empty", "", "", CompletionKind.Property)]
    [InlineData("[Math]::", "Pow", "Po", "(2, 3)", CompletionKind.Method)]
    [InlineData("[System.Collections.Generic.List[int]]::", "new", "ne", "(2)", CompletionKind.Method)]
    [InlineData("[System.Collections.Generic.Dictionary[string, int]]::", "new", "ne", "(2)", CompletionKind.Method)]
    public Task CtrlSpaceCompletesStaticMembersWithoutRunningTheStatement(string receiver, string member, string prefix,
        string arguments, CompletionKind kind) => WithStoppedEditorAsync(async ui =>
    {
        var window = ui.Shell.Window;
        var start = ui.PlaceMemberCaret(member);
        ui.Editor.Select(start, member.Length);
        if (prefix.Length == 0)
        {
            Press(window, Key.Back, PhysicalKey.Backspace);
        }
        else
        {
            window.KeyTextInput(prefix);
        }
        var suffix = arguments + Comment;
        var draft = SourceWithMember(prefix, receiver, suffix);
        ui.AssertEditorState(draft, start + prefix.Length, dirty: true);
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen);

        var completionText = kind == CompletionKind.Method ? member + "(" : member;
        var choices = ui.View.VisibleCompletionItems.ToArray();
        var index = Array.IndexOf(choices, completionText);
        Assert.True(index >= 0, $"Expected {completionText} in {string.Join(", ", choices)}.");
        for (var i = 0; i < index; i++)
        {
            Press(window, Key.Down, PhysicalKey.ArrowDown);
        }
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        var item = Assert.IsType<CompletionSuggestionViewModel>(details.DataContext).Item;
        Assert.Equal((completionText, kind, start, prefix.Length),
            (item.CompletionText, item.Kind, item.ReplacementIndex, item.ReplacementLength));
        ui.AssertStillParked();
        if (receiver == "[Math]::" &&
            Environment.GetEnvironmentVariable("PSA_PAUSED_STATIC_ARTIFACT_ROOT") is { Length: > 0 } artifactRoot)
        {
            await UiTestHost.CaptureAsync(window, "paused-static-member-completion.png", artifactRoot);
        }

        Press(window, Key.Tab, PhysicalKey.Tab);
        ui.AssertNoPopup();
        // Acceptance restores the original saved member, so the buffer is clean again.
        ui.AssertEditorState(SourceWithMember(member, receiver, suffix), start + completionText.Length, dirty: false);
        ui.AssertStillParked();
        await ui.AssertSavedBytesAsync();
    }, receiver, member, arguments + Comment);

    [AvaloniaTheory]
    [InlineData("$rows[0].", "InnerF", "InnerFirst", ArraySetup)]
    [InlineData("$rows[-1]?.", "", "InnerLast", ArraySetup)]
    [InlineData("$matrix[0][-1].", "InnerL", "InnerLast", ArraySetup)]
    [InlineData("${station}?.Status.", "InnerS", "InnerStatus", ChainSetup)]
    [InlineData("$station.'Work area'.Rows[-1].", "", "InnerLast", ChainSetup)]
    [InlineData("$station.\"Work area\".Rows[0].", "InnerF", "InnerFirst", ChainSetup)]
    [InlineData("$config['report'].", "Dis", "DisplayName", MapSetup)]
    [InlineData("$ordered['Team''s report'][\"Rows\"][-1]?.", "InnerL", "InnerLast", MapSetup)]
    public Task CtrlSpaceAndTabResolveStoredReceiversInTheStoppedFrame(string receiver, string prefix, string member, string setup) =>
        WithStoppedEditorAsync(async ui =>
        {
            var window = ui.Shell.Window;
            var start = ui.PlaceMemberCaret(SavedPrefix);
            ui.Editor.Select(start, SavedPrefix.Length);
            if (prefix.Length == 0)
            {
                Press(window, Key.Back, PhysicalKey.Backspace);
            }
            else
            {
                window.KeyTextInput(prefix);
            }
            ui.AssertEditorState(SourceWithMember(prefix, receiver, setup: setup), start + prefix.Length, dirty: true);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => ui.View.IsCompletionWindowOpen);
            var choices = ui.View.VisibleCompletionItems.ToArray();
            var index = Array.IndexOf(choices, member);
            Assert.True(index >= 0, $"Expected {member} in {string.Join(", ", choices)}.");
            Assert.DoesNotContain(choices, choice => choice.StartsWith("Inner", StringComparison.Ordinal) && choice != member);
            for (var i = 0; i < index; i++)
            {
                Press(window, Key.Down, PhysicalKey.ArrowDown);
            }
            var item = Assert.IsType<CompletionSuggestionViewModel>(
                UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window).DataContext).Item;
            Assert.Equal((member, CompletionKind.Property, start, prefix.Length),
                (item.CompletionText, item.Kind, item.ReplacementIndex, item.ReplacementLength));
            ui.AssertStillParked();
            if (receiver == "$matrix[0][-1]." &&
                Environment.GetEnvironmentVariable("PSA_PAUSED_ARRAY_ARTIFACT_ROOT") is { Length: > 0 } artifactRoot)
            {
                await UiTestHost.CaptureAsync(window, "paused-array-member-completion.png", artifactRoot);
            }
            if (receiver == "$station.'Work area'.Rows[-1]." &&
                Environment.GetEnvironmentVariable("PSA_PAUSED_CHAIN_ARTIFACT_ROOT") is { Length: > 0 } chainArtifactRoot)
            {
                await UiTestHost.CaptureAsync(window, "paused-member-chain-completion.png", chainArtifactRoot);
            }
            if (receiver == "$config['report']." &&
                Environment.GetEnvironmentVariable("PSA_PAUSED_MAP_ARTIFACT_ROOT") is { Length: > 0 } mapArtifactRoot)
            {
                await UiTestHost.CaptureAsync(window, "paused-dictionary-member-completion.png", mapArtifactRoot);
            }

            Press(window, Key.Tab, PhysicalKey.Tab);
            ui.AssertNoPopup();
            ui.AssertEditorState(SourceWithMember(member, receiver, setup: setup), start + member.Length, dirty: true);
            ui.AssertStillParked();
            await ui.AssertSavedBytesAsync();
        }, receiver, setup: setup);

    [AvaloniaTheory]
    [InlineData(EarlierCode, "$psaOverlayValue = $null", SavedPrefix)]
    [InlineData(EarlierCode, "$psaOverlayValue = $null", DirtyPrefix)]
    [InlineData(LaterCode, "Write-Output 'different code after the stop'", SavedPrefix)]
    [InlineData(LaterCode, "Write-Output 'different code after the stop'", DirtyPrefix)]
    public Task RejectsUnrelatedCodeEditsEvenWithAMemberEdit(string original, string changed, string prefix) =>
        WithStoppedEditorAsync(async ui =>
        {
            var start = ui.PlaceMemberCaret(SavedPrefix);
            await ui.View.ShowCompletionForTestingAsync();
            Assert.True(ui.View.IsCompletionWindowOpen);
            Assert.Equal(Member, Assert.Single(ui.View.VisibleCompletionItems));
            ui.AssertStillParked();
            Press(ui.Shell.Window, Key.Escape, PhysicalKey.Escape);
            ui.AssertNoPopup();

            if (prefix != SavedPrefix)
            {
                ui.Editor.Document.Replace(start, SavedPrefix.Length, prefix);
            }
            var unrelatedOffset = ui.Editor.Text.IndexOf(original, StringComparison.Ordinal);
            Assert.True(unrelatedOffset >= 0);
            ui.Editor.Document.Replace(unrelatedOffset, original.Length, changed);
            var caret = ui.PlaceMemberCaret(prefix) + prefix.Length;
            var draft = SourceWithMember(prefix).Replace(original, changed, StringComparison.Ordinal);
            ui.AssertEditorState(draft, caret, dirty: true);

            // Await the same explicit request as Ctrl+Space so a slow reply cannot pass this assertion.
            await ui.View.ShowCompletionForTestingAsync();

            ui.AssertNoPopup();
            ui.AssertEditorState(draft, caret, dirty: true);
            ui.AssertStillParked();
            await ui.AssertSavedBytesAsync();
        });

    private static async Task WithStoppedEditorAsync(Func<StoppedEditor, Task> test, string receiver = Receiver,
        string savedMember = SavedPrefix, string suffix = Comment, string? setup = null)
    {
        var token = TestContext.Current.CancellationToken;
        var source = SourceWithMember(savedMember, receiver, suffix, setup);
        var directory = Directory.CreateTempSubdirectory("psa-paused-editor-member-overlay-");
        try
        {
            var path = Path.Combine(directory.FullName, "paused-editor-overlay.ps1");
            await File.WriteAllTextAsync(path, source, token);
            var bytes = await File.ReadAllBytesAsync(path, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: directory.FullName);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            Assert.IsType<PowerShellSession>(runspace.Session);
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            Assert.False(document.IsDirty);
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
            Assert.Equal(source, editor.Text);
            editor.CaretOffset = editor.Document.GetLineByNumber(StopLine).Offset + 4;
            Assert.True(view.FocusEditor());

            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(StopLine));
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped &&
                document.CurrentExecutionLine == StopLine && runspace.SelectedCallStackFrame is not null);

            var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            var frame = Assert.IsType<DebuggerCallStackFrameViewModel>(runspace.SelectedCallStackFrame);
            Assert.Equal(path, document.SourcePath);
            Assert.Equal(path, stop.ScriptPath);
            Assert.Equal(StopLine, stop.Line);
            Assert.True(stop.StopId > 0);
            Assert.False(stop.IsAttachedRunspace);
            Assert.False(stop.WasOwnedScriptBreakpoint);
            Assert.Equal(0, stop.ActiveFrameIndex);
            Assert.Equal(stop.ActiveFrameIndex, frame.Index);
            Assert.Equal(Leaf, frame.FunctionName);
            Assert.True(frame.FrameInfo.HasVerifiedLocalScope);
            Assert.Equal(source, frame.FrameInfo.DataTips?.SourceText);

            var command = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
            command.Text = ConsoleDraft;
            command.CaretIndex = ConsoleCaret;
            await test(new(shell, runspace, document, view, editor, command, stop, frame,
                runspace.ConsoleTranscript, path, bytes, receiver, suffix));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string SourceWithMember(string member, string receiver = Receiver, string suffix = Comment,
        string? setup = null)
    {
        var result = Source.Replace(Receiver + SavedPrefix + Comment, receiver + member + suffix, StringComparison.Ordinal);
        if (setup is not null)
        {
            return result.Replace(EarlierCode, setup, StringComparison.Ordinal);
        }
        if (receiver.StartsWith('['))
        {
            return result;
        }
        var assignment = receiver.StartsWith("${", StringComparison.Ordinal)
            ? receiver[..(receiver.IndexOf('}') + 1)]
            : receiver[..^1];
        return result.Replace(EarlierCode, assignment + " = $value", StringComparison.Ordinal);
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private sealed record StoppedEditor(UiShellHandle Shell, RunspaceTabViewModel Runspace, DocumentTabViewModel Document,
        DocumentEditorView View, TextEditor Editor, TextBox Command, DebugStopInfo Stop,
        DebuggerCallStackFrameViewModel Frame, string Transcript, string Path, byte[] SavedBytes, string ReceiverSyntax,
        string MemberSuffix)
    {
        public int PlaceMemberCaret(string prefix)
        {
            var line = Editor.Document.GetLineByNumber(StopLine);
            Assert.Equal("    " + ReceiverSyntax + prefix + MemberSuffix, Editor.Document.GetText(line.Offset, line.Length));
            var start = line.Offset + 4 + ReceiverSyntax.Length;
            Editor.CaretOffset = start + prefix.Length;
            Assert.True(View.FocusEditor());
            return start;
        }

        public void AssertEditorState(string expected, int caret, bool dirty)
        {
            Assert.Equal(expected, Editor.Text);
            Assert.Equal(expected, Document.Text);
            Assert.Equal(caret, Editor.CaretOffset);
            Assert.True(Editor.TextArea.IsFocused);
            Assert.Equal(dirty, Document.IsDirty);
        }

        public void AssertNoPopup()
        {
            Assert.False(View.IsCompletionWindowOpen);
            Assert.Empty(View.VisibleCompletionItems);
        }

        public void AssertStillParked()
        {
            Assert.Same(Document, Shell.ViewModel.SelectedDocument);
            Assert.True(Runspace.IsBusy);
            Assert.True(Runspace.IsDebuggerStopped);
            Assert.Same(Stop, Runspace.CurrentDebuggerStop);
            Assert.Same(Frame, Runspace.SelectedCallStackFrame);
            Assert.Equal(Transcript, Runspace.ConsoleTranscript);
            Assert.Equal(ConsoleDraft, Runspace.CommandText);
            Assert.Equal(ConsoleDraft, Command.Text);
            Assert.Equal(ConsoleCaret, Runspace.CommandCaretIndex);
            Assert.Equal(ConsoleCaret, Command.CaretIndex);
        }

        public async Task AssertSavedBytesAsync() =>
            Assert.Equal(SavedBytes, await File.ReadAllBytesAsync(Path, TestContext.Current.CancellationToken));
    }
}
