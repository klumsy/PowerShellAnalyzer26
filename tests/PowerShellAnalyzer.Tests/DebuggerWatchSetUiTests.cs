using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task WatchSetTransfersBetweenWorkbenchAndPrivateDebuggerWithoutEvaluatingOrSavingValues()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new ScriptFile("$station = 'North relay'\n$region = 'West'\n'script completed'\n");
        var folder = Path.GetDirectoryName(files.Path)!;
        var path = Path.Combine(folder, "RouteDebugWatch.json");
        var pathBack = Path.Combine(folder, "PrivateWatch.json");
        var marker = files.ReleasePath.Replace("'", "''", StringComparison.Ordinal);
        var expression = $"$([System.IO.File]::WriteAllText('{marker}', 'evaluated'); 42)";
        var picker = new WatchSetPicker { Export = path, Import = path };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        runspace.WatchEntries.Add(new DebuggerWatchEntryViewModel("$station")
        {
            DisplayValue = "capture never written", RawValue = new object(), IsPinned = true
        });
        runspace.WatchEntries.Add(new DebuggerWatchEntryViewModel(expression));
        Click(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var tool = UiTestHost.FindRequiredDescendant<DebuggerToolView>(shell.Window, "InspectorDebuggerView");
        runspace.IsDebuggerWatchExpanded = true;
        var workbenchActions = tool.FindControl<Button>("WatchSetsButton")!;
        await ClickWatchSetMenuAsync(shell.Window, workbenchActions, "ExportWatchSetAction");
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Exported 2", StringComparison.Ordinal));
        Assert.DoesNotContain("capture never written", await File.ReadAllTextAsync(path, token));
        var expected = new[] { new DebuggerWatchSetEntry("$station", true), new(expression, false) };
        var store = new JsonDebuggerWatchSetStore();
        Assert.Equal(expected, await store.ReadAsync(path, token));

        await vm.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var watchTab = Button(window, "OwnedDebugWatchTab");
        await UiTestHost.WaitForAsync(() => watchTab.Bounds.Width > 0);
        Click(window, watchTab);
        var ownedActions = Button(window, "OwnedDebugWatchSetsButton");
        await ClickWatchSetMenuAsync(window, ownedActions, "OwnedImportWatchSetAction");
        await UiTestHost.WaitForAsync(() => debugger.Watches.Count == 2);
        Assert.Equal(expected.Select(entry => entry.Expression), debugger.Watches.Select(row => row.Expression));
        Assert.True(debugger.Watches[0].IsPinned);
        Assert.All(debugger.Watches, row =>
        {
            Assert.False(row.IsEnabled);
            Assert.Equal("Disabled", row.State);
            Assert.Equal(string.Empty, row.Value);
        });
        Assert.False(debugger.CanEvaluateAllWatches);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-watch-set-import-640.png", shell.ContentRoot)));

        // A normal stop must not implicitly enable or evaluate the imported rows.
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Assert.All(debugger.Watches, row => Assert.False(row.IsEnabled));
        Assert.False(File.Exists(files.ReleasePath));
        picker.Export = pathBack;
        await ClickWatchSetMenuAsync(window, ownedActions, "OwnedExportWatchSetAction");
        await UiTestHost.WaitForAsync(() => File.Exists(pathBack) && debugger.WatchAvailability.StartsWith("Exported", StringComparison.Ordinal));
        Assert.Equal(expected, await store.ReadAsync(pathBack, token));
        Assert.False(File.Exists(files.ReleasePath));

        var originalRows = debugger.Watches.ToArray();
        var overflow = Path.Combine(folder, "FullWatch.json");
        await store.WriteNewAsync(overflow, Enumerable.Range(0, DebuggerWatchSet.MaxEntries)
            .Select(index => new DebuggerWatchSetEntry($"$extra{index}", false)).ToArray(), token);
        picker.Import = overflow;
        await ClickWatchSetMenuAsync(window, ownedActions, "OwnedImportWatchSetAction");
        await UiTestHost.WaitForAsync(() => debugger.WatchAvailability.StartsWith("Could not import", StringComparison.Ordinal));
        Assert.Equal(originalRows, debugger.Watches);
    }

    [AvaloniaFact]
    public async Task WatchSetImportRejectsAnOldPickerAndNeverChangesExistingRows()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new ScriptFile("'stop not needed'\n");
        var path = Path.Combine(Path.GetDirectoryName(files.Path)!, "WorkbenchWatch.json");
        var store = new JsonDebuggerWatchSetStore();
        await store.WriteNewAsync(path, [new("$station", true), new("$region", true)], token);
        var picker = new WatchSetPicker { Import = path, Delay = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var owner = vm.SelectedRunspace!;
        var existing = new DebuggerWatchEntryViewModel("$station") { IsEnabled = true, DisplayValue = "live boundary" };
        owner.WatchEntries.Add(existing);
        Click(shell.Window, shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var tool = UiTestHost.FindRequiredDescendant<DebuggerToolView>(shell.Window, "InspectorDebuggerView");
        var pending = tool.TransferWatchSetAsync(export: false);
        await picker.Started.Task.WaitAsync(token);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        Assert.NotSame(owner, other);
        vm.SelectedRunspace = owner;
        picker.Delay.SetResult();
        await pending;
        Assert.Same(existing, Assert.Single(owner.WatchEntries));
        Assert.Empty(other.WatchEntries);

        await tool.TransferWatchSetAsync(export: false);
        Assert.Same(existing, owner.WatchEntries[0]);
        Assert.True(existing.IsEnabled);
        Assert.False(existing.IsPinned);
        Assert.Equal("live boundary", existing.DisplayValue);
        var added = Assert.Single(owner.WatchEntries, row => row.Expression == "$region");
        Assert.False(added.IsEnabled);
        Assert.True(added.IsPinned);
        Assert.Same(added, Assert.Single(owner.PinnedWatchEntries));
        Assert.Empty(other.WatchEntries);
        await tool.TransferWatchSetAsync(export: false);
        Assert.Equal(2, owner.WatchEntries.Count);
        Assert.StartsWith("All expressions", vm.StatusText);
    }

    private static async Task ClickWatchSetMenuAsync(Window window, Button button, string actionName)
    {
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible && button.Bounds.Width > 0);
        Click(window, button);
        var item = Assert.Single(Assert.IsType<MenuFlyout>(button.Flyout).Items.OfType<MenuItem>(), row => row.Name == actionName);
        await UiTestHost.WaitForAsync(() => TopLevel.GetTopLevel(item) is not null && item.Bounds.Width > 0);
        var popup = TopLevel.GetTopLevel(item)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
    }

    private sealed class WatchSetPicker : IWorkspacePathPicker
    {
        public string? Export { get; set; }
        public string? Import { get; set; }
        public TaskCompletionSource? Delay { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public async Task<string?> PickDebuggerWatchSetPathAsync(Window owner, bool export)
        {
            Started.TrySetResult();
            if (Delay is not null) await Delay.Task;
            return export ? Export : Import;
        }
    }
}
