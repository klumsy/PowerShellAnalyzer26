using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedSourceIdentityUiTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SavingPausedSourceAsACopyLeavesTheMarkersOnTheRunningPath(bool editBeforeSave, bool workspaceOwned)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-paused-source-save-as-");
        try
        {
            var original = Path.Combine(directory.FullName, "running-source.ps1");
            var copy = Path.Combine(directory.FullName, "editor-copy.ps1");
            const string source = "'before'\n'paused statement'\n'after'\n";
            await File.WriteAllTextAsync(original, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: new SaveAsPicker(copy));
            var window = shell.Window;
            window.Width = 1080;
            window.Height = 760;
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(original, token);
            var document = vm.SelectedDocument!;
            if (workspaceOwned)
            {
                Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(original, 2, cancellationToken: token));
            }
            else
            {
                runspace.CommandText = $"Set-PSBreakpoint -Script '{original.Replace("'", "''", StringComparison.Ordinal)}' -Line 2 | Out-Null";
                await vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.Breakpoints.Count == 1);
            }

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => document.CurrentExecutionLine == 2);
            var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            Assert.Equal(original, stop.ScriptPath);
            var native = Assert.Single(runspace.Session.GetBreakpointSnapshot());
            Assert.Equal(original, native.Path);
            Assert.Equal(workspaceOwned, native.IsWorkspaceOwned);
            Assert.Equal(1, native.HitCount);
            Assert.Empty(runspace.SourceBreakpointAnchors);
            Assert.Equal([2], document.BreakpointLines);
            var banner = UiTestHost.FindRequiredDescendant<Border>(window, "EditorDebugBanner");
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            Assert.True(banner.IsEffectivelyVisible);

            await vm.SaveSelectedDocumentAsync(token);
            Assert.Equal(original, document.SourcePath);
            Assert.Equal([2], document.BreakpointLines);
            Assert.Equal(native, Assert.Single(runspace.Session.GetBreakpointSnapshot()));

            if (editBeforeSave)
            {
                editor.Document.Insert(0, "# only in the copy\n");
                Assert.Null(document.CurrentExecutionLine);
                Assert.True(document.ExecutionSourceMismatch);
            }

            Assert.True(editor.TextArea.Focus());
            PressSaveAs(window);
            await UiTestHost.WaitForAsync(() => document.SourcePath == copy && !vm.IsDocumentFileOperationInProgress);
            Assert.Same(document, vm.SelectedDocument);
            Assert.Equal(document.Text, await File.ReadAllTextAsync(copy, token));
            Assert.Equal(source, await File.ReadAllTextAsync(original, token));
            Assert.Equal(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.Null(document.CurrentExecutionLine);
            Assert.False(document.ExecutionSourceMismatch);
            Assert.False(banner.IsEffectivelyVisible);
            Assert.Empty(document.BreakpointLines);
            Assert.Equal(native, Assert.Single(runspace.Session.GetBreakpointSnapshot()));
            if (!editBeforeSave && !workspaceOwned)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-save-as-copy-while-paused.png", shell.ContentRoot)));
            }

            await vm.OpenDocumentFromPathAsync(original, token);
            var reopened = vm.SelectedDocument!;
            Assert.NotSame(document, reopened);
            Assert.Equal(2, reopened.CurrentExecutionLine);
            Assert.Equal([2], reopened.BreakpointLines);
            Assert.Empty(document.BreakpointLines);
            Assert.False(document.ShowDebuggerBanner);
            Assert.Equal(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.Equal(native, Assert.Single(runspace.Session.GetBreakpointSnapshot()));
            if (!editBeforeSave && !workspaceOwned)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-save-as-reopened-running-source.png", shell.ContentRoot)));
            }
            await vm.StepOverCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => reopened.CurrentExecutionLine == 3);
            Assert.Equal(original, runspace.CurrentDebuggerStop?.ScriptPath);
            Assert.NotEqual(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !reopened.ShowDebuggerBanner);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task FirstSaveWhilePausedKeepsTheMarkerWhenTheTabStillOwnsTheRunningWorkingCopy()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-paused-source-first-save-");
        try
        {
            var savedPath = Path.Combine(directory.FullName, "first-save.ps1");
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: directory.FullName,
                workspacePicker: new SaveAsPicker(savedPath));
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            var document = vm.SelectedDocument!;
            Assert.Null(document.SourcePath);
            document.Text = "'first statement'\n'last statement'\n";
            await vm.StepIntoCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => document.CurrentExecutionLine == 1);
            var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            Assert.Equal(document.WorkingCopyPath, stop.ScriptPath);

            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            Assert.True(editor.TextArea.Focus());
            PressSaveAs(shell.Window);
            await UiTestHost.WaitForAsync(() => document.SourcePath == savedPath && !vm.IsDocumentFileOperationInProgress);
            Assert.Equal(document.Text, await File.ReadAllTextAsync(savedPath, token));
            Assert.Equal(stop.ScriptPath, document.WorkingCopyPath);
            Assert.Equal(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.Equal(1, document.CurrentExecutionLine);
            Assert.False(document.ExecutionSourceMismatch);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !document.ShowDebuggerBanner);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void PressSaveAs(Window window)
    {
        const RawInputModifiers saveAs = RawInputModifiers.Control | RawInputModifiers.Shift;
        window.KeyPress(Key.S, saveAs, PhysicalKey.S, null);
        window.KeyRelease(Key.S, saveAs, PhysicalKey.S, null);
    }

    private sealed class SaveAsPicker(string path) : IWorkspacePathPicker
    {
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(path);
    }
}
