using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointAnchorUiTests
{
    [AvaloniaFact]
    public async Task DuplicateInsertionAndFirstSaveBindTheOriginalOccurrenceInItsRunspace()
    {
        var directory = Directory.CreateTempSubdirectory("psa-anchor-ui-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var owner = vm.SelectedRunspace!;
            var document = vm.SelectedDocument!;
            document.Text = "'before'\r\n'original'\r\n'after'";
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.Text == document.Text);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([2]));
            var breakpoint = Assert.Single(owner.LineBreakpoints);
            var id = breakpoint.Id;
            var workingPath = breakpoint.Path;

            editor.Document.Insert(editor.Document.GetLineByNumber(2).Offset, "'original'\r\n");
            await UiTestHost.WaitForAsync(() => document.PendingBreakpointLines.SequenceEqual([3]));
            Assert.Equal(3, breakpoint.Line);
            Assert.Equal("Pending", breakpoint.State);
            Assert.Same(breakpoint, Assert.Single(owner.LineBreakpoints));

            editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => owner.LineBreakpoints.Count == 2);
            var duplicate = Assert.Single(owner.LineBreakpoints, row => row.Id != id);
            await vm.ToggleBreakpointEnabledCommand.ExecuteAsync(duplicate);
            Assert.False(duplicate.Enabled);
            Assert.Same(breakpoint, Assert.Single(owner.LineBreakpoints, row => row.Id == id));

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var other = vm.SelectedRunspace!;
            Assert.Empty(other.LineBreakpoints);
            Assert.Empty(document.BreakpointLines);
            vm.SelectedRunspace = owner;
            Assert.Equal([3], document.PendingBreakpointLines);

            var path = Path.Combine(directory.FullName, "first-save.ps1");
            await vm.SaveSelectedDocumentAsAsync(path, TestContext.Current.CancellationToken);
            Assert.NotEqual(workingPath, path);
            Assert.Equal(path, breakpoint.Path);
            Assert.Equal(3, breakpoint.Line);
            Assert.True(breakpoint.IsPending);
            Assert.Equal(id, breakpoint.Id);

            Assert.True(editor.TextArea.Focus());
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped && document.CurrentExecutionLine == 3);
            Assert.False(breakpoint.IsPending);
            Assert.Same(breakpoint, Assert.Single(owner.LineBreakpoints, row => row.Id == id));
            Assert.False(duplicate.Enabled);
            Assert.Equal(path, breakpoint.Path);
            Assert.Contains("original", owner.ResultRows);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "breakpoint-after-first-save.png", shell.ContentRoot)));

            editor.Document.Insert(0, "# edited while paused\r\n");
            Assert.Equal([3, 4], document.PendingBreakpointLines);
            Assert.Equal([3], document.DisabledBreakpointLines);
            Assert.Null(document.CurrentExecutionLine);
            Assert.True(document.ExecutionSourceMismatch);
            Assert.Contains("running source differs", document.DebugLocationSummary, StringComparison.Ordinal);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "breakpoint-pending-after-edit.png", shell.ContentRoot)));

            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && !document.ShowDebuggerBanner);
            Assert.Equal(4, breakpoint.Line);
            Assert.Equal(id, breakpoint.Id);
            Assert.Empty(other.LineBreakpoints);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task DeletedStatementDoesNotStopAtItsFormerLineAndUndoRestoresTheSameBreakpoint()
    {
        var directory = Directory.CreateTempSubdirectory("psa-anchor-deletion-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var path = Path.Combine(directory.FullName, "deletion.ps1");
            const string saved = "'before'\n'only-stop'\n'after'";
            await File.WriteAllTextAsync(path, saved, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var runspace = vm.SelectedRunspace!;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.Text == saved);
            var line = editor.Document.GetLineByNumber(2);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = line.Offset;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([2]));
            var breakpoint = Assert.Single(runspace.LineBreakpoints);

            editor.Document.Remove(line.Offset, line.TotalLength);
            Assert.True(breakpoint.IsUnbound);
            Assert.Equal("Unbound", breakpoint.State);
            Assert.False(breakpoint.CanNavigate);
            Assert.Empty(document.BreakpointLines);

            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("after"));
            Assert.Same(breakpoint, Assert.Single(runspace.LineBreakpoints));
            Assert.False(runspace.IsDebuggerStopped);
            Assert.DoesNotContain("only-stop", runspace.ResultRows);
            Assert.Equal(saved, await File.ReadAllTextAsync(path, token));

            editor.Document.UndoStack.Undo();
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([2]));
            Assert.False(breakpoint.IsUnbound);
            Assert.Equal(2, breakpoint.Line);
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 2);
            Assert.Same(breakpoint, Assert.Single(runspace.LineBreakpoints));
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
