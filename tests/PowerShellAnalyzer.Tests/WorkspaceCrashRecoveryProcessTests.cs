using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceCrashRecoveryProcessTests
{
    private const string ChildProfile = "PSA_TEST_CRASH_RECOVERY_PROFILE";
    private const string InitialSource = "'last saved'";
    private const string AfterCrash = "'newer on disk'";
    private const string Draft = "# Work in progress\nGet-Process | Sort-Object CPU -Descending";

    [AvaloniaFact]
    public async Task RestoresTheLastCheckpointAfterKillingAnActualWorkbenchProcess()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-crash-process-");
        try
        {
            var project = root.CreateSubdirectory("Scripts").FullName;
            var source = Path.Combine(project, "Report.ps1");
            await File.WriteAllTextAsync(source, InitialSource, token);
            var notes = Directory.CreateDirectory(Path.Combine(project, "Notes"));
            var explorerSelection = Path.Combine(notes.FullName, "Next task.ps1");
            await File.WriteAllTextAsync(explorerSelection, "throw 'do not open or run'", token);
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add(typeof(WorkspaceCrashRecoveryProcessTests).Assembly.Location);
            start.ArgumentList.Add("-method");
            start.ArgumentList.Add($"{typeof(WorkspaceCrashRecoveryProcessTests).FullName}.{nameof(CheckpointChild)}");
            start.ArgumentList.Add("-explicit");
            start.ArgumentList.Add("only");
            start.Environment[ChildProfile] = root.FullName;
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the crash recovery test process.");
            var stdout = child.StandardOutput.ReadToEndAsync(token);
            var stderr = child.StandardError.ReadToEndAsync(token);
            var ready = Path.Combine(root.FullName, "checkpoint-ready");
            try
            {
                await UiTestHost.WaitForAsync(() => File.Exists(ready) || child.HasExited, timeoutMs: 30_000);
                if (child.HasExited)
                    Assert.Fail($"Checkpoint process exited before crash: {await stdout} {await stderr}");
                var store = new JsonWorkspaceSessionStore();
                using var rival = await store.TryAcquireAsync(root.FullName, token);
                Assert.Null(rival);
                Assert.Single(Directory.EnumerateFiles(Path.Combine(root.FullName, "Workspace"), ".session-*.tmp"));
            }
            finally
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
            }

            await File.WriteAllTextAsync(source, AfterCrash, token);
            await using var reopened = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = reopened.ViewModel;
            reopened.Window.Width = 1020;
            reopened.Window.Height = 700;
            await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("after an unexpected exit", StringComparison.Ordinal));
            Assert.True(vm.WorkspaceCrashRecoveryEnabled);
            var restored = Assert.Single(vm.Documents);
            Assert.Equal(Draft, restored.Text);
            Assert.Equal(8, restored.CaretOffset);
            Assert.True(restored.IsDirty);
            Assert.Null(restored.SourcePath);
            Assert.Equal(source, restored.RecoveredFromPath);
            Assert.Equal(project, vm.WorkspaceFolderPath);
            Assert.True(Assert.Single(vm.FileExplorerItems, row => row.Name == "Notes").IsExpanded);
            Assert.Equal(explorerSelection, vm.SelectedFileExplorerItem?.FullPath);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root.FullName, "Workspace"), ".session-*.tmp"));
            Assert.Equal(AfterCrash, await File.ReadAllTextAsync(source, token));
            Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, entry => entry.HasCommandText || entry.Entries.Count > 0);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(reopened.Window, "workspace-crash-recovered.png", reopened.ContentRoot)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact(Explicit = true)]
    public async Task CheckpointChild()
    {
        var root = Environment.GetEnvironmentVariable(ChildProfile);
        Assert.NotNull(root);
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(root,
            workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var folder = Path.Combine(root, "Scripts");
        await vm.OpenFolderAsync(folder, token);
        await vm.OpenDocumentFromPathAsync(Path.Combine(folder, "Report.ps1"), token);
        var document = vm.SelectedDocument!;
        await vm.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
        Assert.True(vm.WorkspaceCrashRecoveryEnabled);
        var branch = Assert.Single(vm.FileExplorerItems, row => row.Name == "Notes");
        branch.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => branch.ChildrenLoaded);
        vm.SelectedFileExplorerItem = Assert.Single(branch.Children);
        document.Text = Draft;
        document.CaretOffset = 8;
        var store = shell.Host.Services.GetRequiredService<IWorkspaceSessionStore>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        WorkspaceSession committed;
        while (true)
        {
            var checkpoint = await store.LoadAsync(root, deadline.Token);
            if (checkpoint is { IsCrashCheckpoint: true, Explorer.Selected: "Notes/Next task.ps1" } &&
                checkpoint.Tabs.Any(tab => tab.Draft == Draft && tab.Caret == 8))
            {
                committed = checkpoint;
                break;
            }
            await Task.Delay(80, deadline.Token);
        }
        // Simulate termination after the next write was prepared but before publication.
        using var unpublished = await store.PrepareAsync(root,
            committed with { Tabs = [Assert.Single(committed.Tabs) with { Draft = "'not committed'" }] }, deadline.Token);
        await File.WriteAllTextAsync(Path.Combine(root, "checkpoint-ready"), "ready", token);
        await Task.Delay(TimeSpan.FromSeconds(40), token);
        Assert.Fail("The parent did not interrupt the child process.");
    }
}
