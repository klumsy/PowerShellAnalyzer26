using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointSetUiTests
{
    [AvaloniaFact]
    public async Task SetsMenuTransplantsReviewedRulesAndPersistsThemWithoutEnabling()
    {
        using var files = new BreakpointSetTests.Files();
        var token = TestContext.Current.CancellationToken;
        var sourcePath = files.WriteScript(files.SourceRoot);
        var targetPath = files.WriteScript(files.TargetRoot);
        var profile = Path.Combine(files.Root, "profile");
        var picker = new Picker(files.SetPath);
        await using (var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: profile, persistBreakpoints: true, workspacePicker: picker))
        {
            var vm = shell.ViewModel;
            var source = Assert.Single(vm.Runspaces);
            await vm.OpenFolderAsync(files.SourceRoot, token);
            await vm.OpenDocumentFromPathAsync(sourcePath, token);
            vm.SelectedDocument!.CaretLine = 2;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var line = Assert.Single(source.Breakpoints);
            Assert.Null(await vm.ApplyBreakpointPolicyAsync(source, line, "$marker -eq 3", new(BreakpointHitMode.Exactly, 2)));
            await AddNamedAsync(source, "Write-Output");

            shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            manager.Width = manager.MinWidth;
            await PickAsync(manager, "ExportBreakpointSetItem");
            await UiTestHost.WaitForAsync(() => source.StatusText.StartsWith("Exported 2", StringComparison.Ordinal));
            Assert.True(File.Exists(files.SetPath));

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var target = vm.SelectedRunspace!;
            await vm.OpenFolderAsync(files.TargetRoot, token);
            var peer = await AddNamedAsync(target, "Write-Output");
            var review = await ReviewAsync();
            Assert.Equal("1 ready, 1 skipped | " + target.Name, review.FindControl<TextBlock>("ReviewSummary")!.Text);
            var rows = review.FindControl<ListBox>("ReviewedSetRows")!.ItemsSource!.Cast<BreakpointSetReviewDisplay>().ToArray();
            Assert.Contains(rows, row => row.Target == "jobs/Dispatch.ps1:2" && row.Rule.Contains("$marker -eq 3", StringComparison.Ordinal));
            Assert.Contains(rows, row => row.Target == "Command Write-Output" && row.State == "Skipped");
            Assert.True(review.FindControl<Button>("CancelBreakpointSetButton")!.IsFocused);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "breakpoint-sets-manager-560.png", shell.ContentRoot)));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "breakpoint-set-review.png", shell.ContentRoot)));
            await File.WriteAllTextAsync(targetPath, "# changed after review\n" + BreakpointSetTests.Source, token);
            Click(review, review.FindControl<Button>("ConfirmBreakpointSetButton")!);
            await UiTestHost.WaitForAsync(() => target.StatusText.EndsWith("Nothing was imported.", StringComparison.Ordinal));
            Assert.Same(peer, Assert.Single(target.Breakpoints));

            await File.WriteAllTextAsync(targetPath, BreakpointSetTests.Source, token);
            review = await ReviewAsync();
            Click(review, review.FindControl<Button>("ConfirmBreakpointSetButton")!);
            await UiTestHost.WaitForAsync(() => target.StatusText.StartsWith("Imported 1", StringComparison.Ordinal));
            var imported = Assert.Single(target.Breakpoints, row => row.Kind == BreakpointKind.Line);
            Assert.Equal(targetPath, imported.Path);
            Assert.False(imported.Enabled || imported.IsUnbound || imported.IsPending);
            Assert.True(imported.CanNavigate);
            Assert.Null(target.SourceBreakpointAnchors[imported.Id].Witness);
            Assert.True(peer.Enabled);
            Assert.True(line.Enabled);

            async Task<BreakpointViewModel> AddNamedAsync(RunspaceTabViewModel runspace, string name)
            {
                var (row, error) = await vm.AddNamedBreakpointAsync(runspace, BreakpointKind.Command, name,
                    VariableBreakpointAccess.Write, sourcePath: null);
                Assert.Null(error);
                return Assert.IsType<BreakpointViewModel>(row);
            }

            async Task<BreakpointSetReviewWindow> ReviewAsync()
            {
                await PickAsync(manager, "ImportBreakpointSetItem");
                await UiTestHost.WaitForAsync(() => manager.OwnedWindows.OfType<BreakpointSetReviewWindow>().Any(dialog => dialog.IsVisible));
                return Assert.Single(manager.OwnedWindows.OfType<BreakpointSetReviewWindow>());
            }
        }

        await using var reopened = await UiTestHost.LaunchMainWindowAsync(artifactRoot: profile, persistBreakpoints: true);
        await reopened.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var restored = Assert.Single(reopened.ViewModel.SelectedRunspace!.Breakpoints, row => row.Kind == BreakpointKind.Line);
        Assert.Equal(targetPath, restored.Path);
        Assert.False(restored.Enabled);
        Assert.Equal("$marker -eq 3", restored.Condition);
    }

    private static async Task PickAsync(BreakpointsWindow window, string action)
    {
        var button = window.FindControl<Button>("BreakpointSetsButton")!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible && button.Bounds.Width > 0);
        Click(window, button);
        var item = Assert.Single(Assert.IsType<MenuFlyout>(button.Flyout).Items.OfType<MenuItem>(), row => row.Name == action);
        await UiTestHost.WaitForAsync(() => TopLevel.GetTopLevel(item) is not null && item.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(item)!, item);
    }

    private static void Click(TopLevel owner, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), owner)!.Value;
        owner.MouseDown(point, MouseButton.Left);
        owner.MouseUp(point, MouseButton.Left);
    }

    private sealed class Picker(string path) : IWorkspacePathPicker
    {
        public Task<string?> PickBreakpointSetPathAsync(Window owner, bool export) => Task.FromResult<string?>(path);
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    }
}
