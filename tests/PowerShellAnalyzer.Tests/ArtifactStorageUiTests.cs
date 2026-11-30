using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace PowerShellAnalyzer.Tests;

public sealed class ArtifactStorageUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UntitledDebuggingUsesTheArtifactRootAndReportsWriteFailures(bool writable)
    {
        var directory = Directory.CreateTempSubdirectory("psa-debug-artifacts-");
        var artifactRoot = Path.Combine(directory.FullName, "storage");
        try
        {
            if (!writable)
            {
                await File.WriteAllTextAsync(artifactRoot, "A file cannot be a directory.");
            }

            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot);
            var document = Assert.Single(shell.ViewModel.Documents);
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            const string script = "$count = 2\nWrite-Output $count";

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                document.Text = script;
                document.CaretLine = 2;
                document.CaretColumn = 1;
                document.CaretOffset = script.IndexOf('\n') + 1;
            });

            await shell.ViewModel.ToggleBreakpointCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(2));
            await shell.ViewModel.StartOrContinueDebugCommand.ExecuteAsync(null);

            Assert.Null(document.SourcePath);
            var workingCopy = Assert.IsType<string>(document.WorkingCopyPath);
            Assert.StartsWith("DebugSessions" + Path.DirectorySeparatorChar, Path.GetRelativePath(artifactRoot, workingCopy));

            if (writable)
            {
                await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 2);
                Assert.Equal(script, await File.ReadAllTextAsync(workingCopy));
                await shell.ViewModel.StartOrContinueDebugCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
            }
            else
            {
                Assert.StartsWith("Cannot prepare the debug script:", runspace.StatusText);
                Assert.False(runspace.IsBusy);
                Assert.False(File.Exists(workingCopy));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
