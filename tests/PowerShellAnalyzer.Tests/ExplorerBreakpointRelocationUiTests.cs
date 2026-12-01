using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerBreakpointRelocationUiTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Source = """
        $station = 'North relay'
        'trace'
        'condition'
        'complete'
        """;

    [AvaloniaFact]
    public async Task RenamingRetargetsNativeBindingsInBothRunspacesWithoutChangingConsoleBreakpoints()
    {
        var root = Directory.CreateTempSubdirectory("psa-breakpoint-rename-");
        try
        {
            var original = Path.Combine(root.FullName, "Station.ps1");
            var moved = Path.Combine(root.FullName, "Station Health.ps1");
            await File.WriteAllTextAsync(original, Source, Token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var first = Assert.Single(vm.Runspaces);
            await vm.OpenFolderAsync(root.FullName, Token);
            await vm.OpenDocumentFromPathAsync(original, Token);
            var document = vm.SelectedDocument!;
            var trace = await AddLineAsync(vm, 2);
            var stop = await AddLineAsync(vm, 3);
            Assert.Null(await vm.ApplyBreakpointTracepointAsync(first, trace, new("Observe station", ["station"])));
            var hit = new BreakpointHitFilter(BreakpointHitMode.Exactly, 1);
            Assert.Null(await vm.ApplyBreakpointPolicyAsync(first, stop, "$station -eq 'North relay'", hit));
            first.CommandText = $"$null = Set-PSBreakpoint -Script '{original}' -Line 4 -Action {{}}";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => first.Breakpoints.Count == 3 && !first.IsBusy);
            var console = Assert.Single(first.Session.GetBreakpointSnapshot(), point => !point.IsWorkspaceOwned);

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            var otherLine = await AddLineAsync(vm, 1);
            var (command, commandError) = await vm.AddNamedBreakpointAsync(second, BreakpointKind.Command, "Write-*",
                VariableBreakpointAccess.Write, original);
            Assert.Null(commandError);
            Assert.NotNull(command);
            var (variable, variableError) = await vm.AddNamedBreakpointAsync(second, BreakpointKind.Variable, "station",
                VariableBreakpointAccess.ReadWrite, original);
            Assert.Null(variableError);
            Assert.NotNull(variable);
            await vm.ToggleBreakpointEnabledCommand.ExecuteAsync(variable);
            await vm.ToggleWorkspaceBreakpointMuteCommand.ExecuteAsync(null);
            vm.SelectedRunspace = first;
            var rename = vm.CaptureExplorerRename(Assert.Single(vm.FileExplorerItems))!;
            Assert.Null(await rename(Path.GetFileName(moved)));
            Assert.False(File.Exists(original));
            Assert.Equal(moved, document.SourcePath);
            Assert.Equal(Source, document.Text);
            Assert.Equal(new[] { 2, 3 }, document.BreakpointLines);
            Assert.Contains("Moved 5 workspace breakpoints", vm.StatusText);
            Assert.Contains("Console-authored breakpoints stay", vm.StatusText);
            Assert.Same(trace, Assert.Single(first.Breakpoints, row => row.IsTracepoint));
            Assert.Same(stop, Assert.Single(first.Breakpoints, row => row.HitFilter is not null));
            Assert.Equal(hit, stop.HitFilter);
            Assert.Equal(moved, trace.Path);
            Assert.Equal(moved, stop.Path);
            Assert.Equal(console, Assert.Single(first.Session.GetBreakpointSnapshot(), point => !point.IsWorkspaceOwned));
            var secondPoints = second.Session.GetBreakpointSnapshot();
            Assert.All(secondPoints, point =>
            {
                Assert.Equal(moved, point.Path);
                Assert.True(point.IsMuted);
            });
            Assert.Equal(BreakpointKind.Line, Assert.Single(secondPoints, point => point.Id == otherLine.Id).Kind);
            Assert.Equal("Write-*", Assert.Single(secondPoints, point => point.Id == command.Id).Target);
            var named = Assert.Single(secondPoints, point => point.Id == variable.Id);
            Assert.False(named.Enabled);
            Assert.Equal(VariableBreakpointAccess.ReadWrite, named.Access);

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped && document.CurrentExecutionLine == 3);
            var capture = Assert.Single(first.TraceCaptures);
            Assert.Equal("North relay", Assert.Single(capture.Values).DisplayValue);
            Assert.Equal(1, stop.HitCount);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.Contains("complete"));

            shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "explorer-relocated-breakpoints.png", shell.ContentRoot)));
            manager.Close();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task MovingAChangedSourceKeepsTheDraftAndSuppressesUnverifiedLineBindings()
    {
        var root = Directory.CreateTempSubdirectory("psa-breakpoint-move-");
        try
        {
            var originalFolder = root.CreateSubdirectory("Station scripts");
            var destination = root.CreateSubdirectory("Archive");
            var original = Path.Combine(originalFolder.FullName, "Station.ps1");
            var moved = Path.Combine(destination.FullName, originalFolder.Name, "Station.ps1");
            var profile = root.CreateSubdirectory("Profile").FullName;
            await File.WriteAllTextAsync(original, Source, Token);
            var store = new JsonBreakpointWorkspaceStore();
            var dormant = new SavedWorkspaceBreakpoint("runspace2", BreakpointKind.Command, original, 0, 0, false, "Write-*");
            await store.SaveAsync(profile, [dormant], Token);
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true))
            {
                var vm = shell.ViewModel;
                var owner = Assert.Single(vm.Runspaces);
                await vm.OpenFolderAsync(root.FullName, Token);
                await vm.OpenDocumentFromPathAsync(original, Token);
                var document = vm.SelectedDocument!;
                var row = await AddLineAsync(vm, 2);
                var draft = "# unsaved\n" + Source;
                document.Text = draft;
                const string newDisk = "'different content'\n'no longer the same statement'\n";
                await File.WriteAllTextAsync(original, newDisk, Token);
                var folder = Assert.Single(vm.FileExplorerItems, item => item.FullPath == originalFolder.FullName);
                var move = vm.CaptureExplorerMove(folder)!.Value;
                Assert.Null(await move.Apply(destination.FullName));
                Assert.Equal(moved, document.SourcePath);
                Assert.Equal(draft, document.Text);
                Assert.Equal(Source, document.LastSavedText);
                Assert.Equal(newDisk, await File.ReadAllTextAsync(moved, Token));
                Assert.Same(row, Assert.Single(owner.Breakpoints));
                Assert.True(row.IsUnbound);
                Assert.Empty(document.BreakpointLines);
                Assert.Contains("needs source rebind", vm.StatusText);
                var native = Assert.Single(owner.Session.GetBreakpointSnapshot());
                Assert.True(native.IsBindingSuppressed);
                Assert.Equal(moved, native.Path);
                await vm.DebugDocumentCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.Contains("complete"));
                Assert.False(owner.IsDebuggerStopped);

                await vm.FlushProfileWritesAsync();
                var definitions = await store.LoadAsync(profile, Token);
                Assert.Equal(2, definitions.Count);
                Assert.All(definitions, definition => Assert.Equal(moved, definition.SourcePath));
                Assert.NotNull(Assert.Single(definitions, definition => definition.Kind == BreakpointKind.Line).Anchor);
                await vm.NewRunspaceCommand.ExecuteAsync(null);
                var restored = Assert.Single(vm.SelectedRunspace!.Breakpoints);
                Assert.Equal(moved, restored.Path);
                Assert.False(restored.Enabled);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task<BreakpointViewModel> AddLineAsync(MainWindowViewModel vm, int line)
    {
        var runspace = vm.SelectedRunspace!;
        var before = runspace.Breakpoints.Select(row => row.Id).ToHashSet();
        var document = vm.SelectedDocument!;
        document.CaretOffset = Source.Split('\n').Take(line - 1).Sum(text => text.Length + 1);
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        return Assert.Single(runspace.Breakpoints, row => !before.Contains(row.Id));
    }
}
