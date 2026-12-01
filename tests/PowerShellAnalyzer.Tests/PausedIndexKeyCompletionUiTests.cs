using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedIndexKeyCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(false, false, "", 0)]
    [InlineData(false, true, "", 0)]
    [InlineData(true, false, "", 0)]
    [InlineData(true, true, "", 0)]
    [InlineData(false, true, "'O''B", 5)]
    [InlineData(true, true, "\"OTypo\"", 2)]
    public async Task CtrlSpaceAndTabCompleteStoredKeysWithoutAdvancingTheStop(bool console, bool conditional, string draftKey, int prefixLength)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-paused-key-");
        try
        {
            var receiver = conditional ? "${stations}?[" : "$stations[";
            const string original = "'North station'";
            const string accepted = "'O''Brien dock'";
            const string suffix = "] | Out-Null # keep";
            const int stopLine = 5;
            var source = $$"""
                function Invoke-StationCheck {
                    $stations = [ordered]@{ 'North station' = 42; "O'Brien dock" = 137 }
                    function local:TabExpansion2 { throw 'stored keys must not run a completer' }
                    $parked = 'before lookup'
                    {{receiver}}{{original}}{{suffix}}
                    $parked = 'after lookup'
                    $parked
                }
                Invoke-StationCheck
                """;
            var saved = Path.Combine(directory.FullName, "station-check.ps1");
            await File.WriteAllTextAsync(saved, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: directory.FullName);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var runspace = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(saved, token);
            var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
            var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
            var popup = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window).FindControl<Popup>("CommandSuggestionPopup")!;
            editor.CaretOffset = editor.Document.GetLineByNumber(stopLine).Offset + 4;
            Assert.True(view.FocusEditor());
            Press(Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(stopLine));
            Press(Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == stopLine &&
                runspace.SelectedCallStackFrame is not null);
            var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            Assert.Equal((saved, stopLine, 0), (stop.ScriptPath, stop.Line, stop.ActiveFrameIndex));
            Assert.True(stop.CallStack[0].HasVerifiedLocalScope);
            var frame = runspace.SelectedCallStackFrame;
            var transcript = runspace.ConsoleTranscript;

            var start = console ? receiver.Length : source.IndexOf(receiver + original, StringComparison.Ordinal) + receiver.Length;
            if (console)
            {
                command.Text = receiver + draftKey + suffix;
                command.CaretIndex = start + prefixLength;
                Assert.True(command.Focus());
            }
            else
            {
                command.Text = "'Unsubmitted console draft'";
                editor.Select(start, original.Length);
                Press(Key.Back, PhysicalKey.Backspace);
                if (draftKey.Length > 0)
                {
                    window.KeyTextInput(draftKey);
                }
            }
            Assert.False(popup.IsOpen || view.IsCompletionWindowOpen);
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => console ? popup.IsOpen : view.IsCompletionWindowOpen);
            var expected = draftKey.Length == 0 ? new[] { original, accepted } : [accepted];
            Assert.Equal(expected, console ? runspace.CommandSuggestions.Select(row => row.CompletionText)
                : view.VisibleCompletionItems);
            if (expected.Length > 1)
            {
                Press(Key.Down, PhysicalKey.ArrowDown);
            }
            var selected = console ? runspace.SelectedCommandSuggestion :
                UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window).DataContext as CompletionSuggestionViewModel;
            var item = Assert.IsType<CompletionItem>(selected?.Item);
            Assert.Equal((accepted, start, draftKey.Length), (item.CompletionText, item.ReplacementIndex, item.ReplacementLength));
            if (conditional && draftKey.Length == 0)
            {
                await UiTestHost.CaptureAsync(window, console ? "paused-console-dictionary-keys.png" : "paused-editor-dictionary-keys.png",
                    shell.ContentRoot);
            }
            Press(Key.Tab, PhysicalKey.Tab);
            Assert.Equal(console ? receiver + accepted + suffix : source.Remove(start, original.Length).Insert(start, accepted),
                console ? command.Text : editor.Text);
            Assert.Equal(start + accepted.Length, console ? command.CaretIndex : editor.CaretOffset);
            Assert.Equal(console ? source : "'Unsubmitted console draft'", console ? editor.Text : command.Text);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.Same(frame, runspace.SelectedCallStackFrame);
            Assert.Equal(stopLine, stop.Line);
            Assert.Equal(console ? (int?)stopLine : null, document.CurrentExecutionLine);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            Assert.Equal(source, await File.ReadAllTextAsync(saved, token));

            Press(Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
            Assert.Contains("after lookup", runspace.ConsoleTranscript, StringComparison.Ordinal);

            void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physicalKey, null);
                window.KeyRelease(key, modifiers, physicalKey, null);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
