using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerEntryUiTests
{
    [AvaloniaTheory]
    [InlineData("saved")]
    [InlineData("dirty")]
    [InlineData("untitled")]
    public async Task IdleF11StopsAtFirstUserLineAndPausedF11StillSteps(string sourceKind)
    {
        var directory = Directory.CreateTempSubdirectory("psa-entry-ui-");
        var artifactRoot = Path.Combine(directory.FullName, "artifacts");
        var savedPath = Path.Combine(directory.FullName, "entry.ps1");
        var token = TestContext.Current.CancellationToken;
        const string source = "# header\n\n$entryValue = 'ran-user-source'\nWrite-Output $entryValue";
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot);
            var viewModel = shell.ViewModel;
            var runspace = Assert.Single(viewModel.Runspaces);
            if (sourceKind != "untitled")
            {
                await File.WriteAllTextAsync(savedPath, sourceKind == "saved" ? source : "'old saved text'", token);
                await viewModel.OpenDocumentFromPathAsync(savedPath, token);
            }

            var document = viewModel.SelectedDocument!;
            if (sourceKind != "saved")
            {
                document.Text = source;
            }

            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            editor.TextArea.Focus();
            Assert.True(viewModel.StepIntoCommand.CanExecute(null));

            shell.Window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 3, timeoutMs: 12000);
            var firstStopId = runspace.CurrentDebuggerStop!.StopId;
            Assert.True(firstStopId > 0);

            var sourcePath = sourceKind == "untitled" ? Assert.IsType<string>(document.WorkingCopyPath) : savedPath;
            Assert.Same(document, viewModel.SelectedDocument);
            Assert.Equal(sourcePath, runspace.SelectedCallStackFrame?.FrameInfo.ScriptPath);
            Assert.Empty(document.BreakpointLines);
            Assert.Empty(runspace.Breakpoints);
            Assert.DoesNotContain(runspace.DebuggerLocals, local => local.Name == "entryValue" && local.DisplayValue == "ran-user-source");

            shell.Window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 4, timeoutMs: 12000);
            Assert.True(runspace.CurrentDebuggerStop!.StopId > firstStopId);

            shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("ran-user-source"));
            Assert.False(runspace.IsDebuggerStopped);
            Assert.Null(document.CurrentExecutionLine);
            Assert.Empty(runspace.Breakpoints);

            if (sourceKind == "dirty")
            {
                Assert.True(document.IsDirty);
                Assert.Equal("'old saved text'", await File.ReadAllTextAsync(savedPath, token));
            }
            else if (sourceKind == "untitled")
            {
                Assert.Null(document.SourcePath);
                Assert.StartsWith("DebugSessions" + Path.DirectorySeparatorChar, Path.GetRelativePath(artifactRoot, sourcePath));
                Assert.Equal(source, await File.ReadAllTextAsync(sourcePath, token));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task IdleF5RunsPastEntryAndF11IsDisabledDuringAnUnpausedRun()
    {
        var directory = Directory.CreateTempSubdirectory("psa-step-entry-f5-ui-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            var document = Assert.Single(shell.ViewModel.Documents);
            document.Text = "[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'ran'), 'F5 ran'); Start-Sleep -Seconds 30";

            shell.Window.Focus();
            shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await UiTestHost.WaitForAsync(() => runspace.IsBusy && document.WorkingCopyPath is { } path &&
                File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "ran")));
            Assert.False(runspace.IsDebuggerStopped);
            Assert.Null(document.CurrentExecutionLine);
            Assert.False(shell.ViewModel.StepIntoCommand.CanExecute(null));

            shell.Window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
            shell.Window.KeyPress(Key.F5, RawInputModifiers.Shift, PhysicalKey.F5, null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.False(runspace.IsDebuggerStopped);
            Assert.True(shell.ViewModel.StepIntoCommand.CanExecute(null));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
