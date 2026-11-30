using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointAnchorUiTests
{
    [AvaloniaFact]
    public async Task F9CanRemoveAndAddBreakpointsAtTheCurrentLocalStop()
    {
        var directory = Directory.CreateTempSubdirectory("psa-anchor-paused-toggle-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var path = Path.Combine(directory.FullName, "paused-toggle.ps1");
            const string source = "'first'\n'second'\n'after'";
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var runspace = vm.SelectedRunspace!;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.Text == source);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = 0;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([1]));

            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 1);
            var firstStopId = runspace.CurrentDebuggerStop!.StopId;
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = 0;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Count == 0 && !vm.ToggleBreakpointCommand.IsRunning);
            editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([2]));
            Assert.Equal(firstStopId, runspace.CurrentDebuggerStop!.StopId);

            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 2);
            Assert.True(runspace.CurrentDebuggerStop!.StopId > firstStopId);
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("after"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ExternalChangeRejectsF5AndReloadRequiresExplicitRebindForAnUnmatchedBreakpoint()
    {
        var directory = Directory.CreateTempSubdirectory("psa-anchor-reload-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var path = Path.Combine(directory.FullName, "external-edit.ps1");
            const string original = "$n = 1\n'original statement'\n'unchanged statement'\n";
            const string updated = "$n = 1\n'replacement statement'\n# inserted outside the workbench\n'unchanged statement'\n";
            await File.WriteAllTextAsync(path, original, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var runspace = vm.SelectedRunspace!;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.Text == original);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 1);
            var replaced = Assert.Single(runspace.Breakpoints);
            var replacedId = replaced.Id;
            Assert.Null(await vm.ApplyBreakpointConditionAsync(runspace, replaced, "$n -eq 1"));
            editor.CaretOffset = editor.Document.GetLineByNumber(3).Offset;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 2);
            var retained = Assert.Single(runspace.Breakpoints, item => item.Id != replacedId);

            await File.WriteAllTextAsync(path, updated, token);
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.StatusText.Contains("changed on disk", StringComparison.Ordinal));
            Assert.False(runspace.IsDebuggerStopped);
            Assert.DoesNotContain("replacement statement", runspace.ResultRows);
            Assert.Equal(original, document.Text);

            await vm.RevertSelectedDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => editor.Text == updated);
            Assert.Contains("1 breakpoint needs rebind", vm.StatusText, StringComparison.Ordinal);
            Assert.True(replaced.CanRebindSource);
            Assert.Equal(4, retained.Line);
            Assert.Equal([4], document.BreakpointLines);
            Assert.True(Assert.Single(runspace.Session.GetBreakpointSnapshot(), item => item.Id == replacedId).IsBindingSuppressed);

            editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
            shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            manager.FindControl<DataGrid>("BreakpointGrid")!.SelectedItem = replaced;
            var rebind = manager.FindControl<Button>("RebindSourceBreakpointButton")!;
            await UiTestHost.WaitForAsync(() => rebind.IsEffectivelyVisible && rebind.IsEffectivelyEnabled);
            var feedback = manager.FindControl<TextBlock>("BreakpointOperationStatus")!;
            Assert.True(feedback.IsEffectivelyVisible);
            Assert.Contains("1 breakpoint needs rebind", feedback.Text!, StringComparison.Ordinal);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "debugger-unbound-rebind.png", shell.ContentRoot)));
            ((IInvokeProvider)new ButtonAutomationPeer(rebind)).Invoke();
            await UiTestHost.WaitForAsync(() => !replaced.IsUnbound && document.BreakpointLines.SequenceEqual([2, 4]));
            var rebound = Assert.Single(runspace.Session.GetBreakpointSnapshot(), item => item.Id == replacedId);
            Assert.Equal((2, "$n -eq 1", false), (rebound.Line, rebound.Condition, rebound.IsBindingSuppressed));
            manager.Close();

            Assert.True(editor.TextArea.Focus());
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 2);
            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
            var breakpoint = Assert.Single(owner.Breakpoints);
            var id = breakpoint.Id;
            var workingPath = breakpoint.Path;

            editor.Document.Insert(editor.Document.GetLineByNumber(2).Offset, "'original'\r\n");
            await UiTestHost.WaitForAsync(() => document.PendingBreakpointLines.SequenceEqual([3]));
            Assert.Equal(3, breakpoint.Line);
            Assert.Equal("Pending", breakpoint.State);
            Assert.Same(breakpoint, Assert.Single(owner.Breakpoints));

            editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => owner.Breakpoints.Count == 2);
            var duplicate = Assert.Single(owner.Breakpoints, row => row.Id != id);
            await vm.ToggleBreakpointEnabledCommand.ExecuteAsync(duplicate);
            Assert.False(duplicate.Enabled);
            Assert.Same(breakpoint, Assert.Single(owner.Breakpoints, row => row.Id == id));

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var other = vm.SelectedRunspace!;
            Assert.Empty(other.Breakpoints);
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
            Assert.Same(breakpoint, Assert.Single(owner.Breakpoints, row => row.Id == id));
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
            Assert.Empty(other.Breakpoints);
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
            var breakpoint = Assert.Single(runspace.Breakpoints);

            editor.Document.Remove(line.Offset, line.TotalLength);
            Assert.True(breakpoint.IsUnbound);
            Assert.Equal("Unbound", breakpoint.State);
            Assert.False(breakpoint.CanNavigate);
            Assert.Empty(document.BreakpointLines);

            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("after"));
            Assert.Same(breakpoint, Assert.Single(runspace.Breakpoints));
            Assert.False(runspace.IsDebuggerStopped);
            Assert.DoesNotContain("only-stop", runspace.ResultRows);
            Assert.Equal(saved, await File.ReadAllTextAsync(path, token));

            editor.Document.UndoStack.Undo();
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([2]));
            Assert.False(breakpoint.IsUnbound);
            Assert.Equal(2, breakpoint.Line);
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 2);
            Assert.Same(breakpoint, Assert.Single(runspace.Breakpoints));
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
