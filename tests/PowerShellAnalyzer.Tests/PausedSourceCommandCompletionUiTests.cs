using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using static PowerShellAnalyzer.Tests.PausedSourceCommandCompletionTests;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedSourceCommandCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorCompletesAStoppedCommandAndAddsACallerParameterWithoutChangingTheRunningScript()
    {
        using var file = new ScriptFile();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await shell.ViewModel.OpenDocumentFromPathAsync(file.Path, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(file.Path, StopLine, cancellationToken: token));
        await shell.ViewModel.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is { Index: 0 });
        var document = shell.ViewModel.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var stop = runspace.CurrentDebuggerStop;
        var transcript = runspace.ConsoleTranscript;

        var commandStart = Source.IndexOf(LeafLine, StringComparison.Ordinal);
        editor.Document.Replace(commandStart, "ReadProbe".Length, "ReadPr");
        editor.CaretOffset = commandStart + "ReadPr".Length;
        await RequestAsync("ReadProbe", CompletionKind.Command, commandStart, "ReadPr".Length);
        Press(Key.Tab, PhysicalKey.Tab);
        Assert.Equal(Source, editor.Text);
        Assert.Equal(commandStart + "ReadProbe".Length, editor.CaretOffset);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.False(view.IsCompletionWindowOpen);

        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.FunctionName == CallerName);
        runspace.SelectedCallStackFrame = caller;
        var frozenEnd = Source.IndexOf(CallerLine, StringComparison.Ordinal) + "ReadProbe -StationId 'North'".Length;
        editor.Document.Insert(frozenEnd, " -Bri");
        editor.CaretOffset = frozenEnd + " -Bri".Length;
        await RequestAsync("-Brief", CompletionKind.ParameterName, frozenEnd + 1, "-Bri".Length);
        Assert.Same(caller, runspace.SelectedCallStackFrame);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        var list = UiTestHost.FindRequiredDescendant<CompletionList>(window);
        var viewport = editor.TextArea.TextView;
        var viewLeft = viewport.TranslatePoint(default, window)!.Value.X;
        var listLeft = list.TranslatePoint(default, window)!.Value.X;
        Assert.True(viewLeft <= listLeft && listLeft + list.Bounds.Width <= viewLeft + viewport.Bounds.Width,
            "The compact completion list should not cover the inspector.");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "paused-caller-editor-parameter.png", shell.ContentRoot)));

        Press(Key.Tab, PhysicalKey.Tab);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Equal(Source.Insert(frozenEnd, " -Brief"), document.Text);
        Assert.Equal(frozenEnd + " -Brief".Length, editor.CaretOffset);
        Assert.True(document.IsDirty);
        Assert.Equal(Source, await File.ReadAllTextAsync(file.Path, token));
        Assert.Same(caller, runspace.SelectedCallStackFrame);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(transcript, runspace.ConsoleTranscript);

        editor.Document.Replace(frozenEnd, " -Brief".Length, " -Detail Sh");
        editor.CaretOffset = frozenEnd + " -Detail Sh".Length;
        await RequestAsync("Short", CompletionKind.ParameterValue, frozenEnd + " -Detail ".Length, 2);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "paused-caller-editor-value.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        Assert.Equal(Source.Insert(frozenEnd, " -Detail Short"), document.Text);
        Assert.Equal(Source, await File.ReadAllTextAsync(file.Path, token));
        Assert.Same(caller, runspace.SelectedCallStackFrame);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(transcript, runspace.ConsoleTranscript);

        await shell.ViewModel.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains("caller:North/False", runspace.ResultRows);
        Assert.DoesNotContain("caller:North/True", runspace.ResultRows);

        async Task RequestAsync(string text, CompletionKind kind, int start, int length)
        {
            await UiTestHost.WaitForAsync(() => document.Text == editor.Text);
            Assert.True(view.FocusEditor());
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal(text, Assert.Single(view.VisibleCompletionItems));
            var row = UiTestHost.FindRequiredDescendant<CompletionCandidateRow>(window);
            var item = Assert.IsType<CompletionSuggestionViewModel>(row.DataContext).Item;
            Assert.Equal((kind, start, length), (item.Kind, item.ReplacementIndex, item.ReplacementLength));
            Assert.True(editor.TextArea.IsFocused);
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
