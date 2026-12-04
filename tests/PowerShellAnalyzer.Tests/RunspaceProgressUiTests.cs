using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class RunspaceProgressUiTests
{
    [AvaloniaFact]
    public async Task ProgressFlyoutShowsNativeActivityTreeAndUpdatesOnlyTheOwningRunspace()
    {
        var gates = Directory.CreateTempSubdirectory("psa-progress-tree-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 800;
            window.Height = 640;
            var first = Assert.Single(vm.Runspaces);
            first.CommandText = $$"""
                $ProgressPreference = 'Continue'
                Write-Progress -Id 4 -Activity 'Deploy coastal relays' -Status 'Staging the release' -PercentComplete 42 -SecondsRemaining 165
                Write-Progress -Id 5 -ParentId 4 -Activity 'Verify artifact' -Status 'Waiting for the package' -CurrentOperation 'Compare package digest'
                Write-Progress -Id 6 -Activity 'Publish release notes' -Status 'Preparing preview' -PercentComplete 76
                {{Wait("advance")}}
                Write-Progress -Id 5 -ParentId 4 -Activity 'Verify artifact' -Completed
                Write-Progress -Id 4 -Activity 'Deploy coastal relays' -Status 'Promoting staged package' -PercentComplete 92 -SecondsRemaining 7
                {{Wait("finish")}}
                'deployed'
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            var button = UiTestHost.FindRequiredDescendant<Button>(window, "RunspaceProgressButton");
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            var pane = Assert.IsAssignableFrom<Control>(flyout.Content);
            await UiTestHost.WaitForAsync(() => first.ProgressActivityCount == 3 && button.IsEffectivelyVisible && button.Bounds.Width > 0);
            first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            Assert.True(button.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && pane.Bounds.Width > 0);
            var list = UiTestHost.FindRequiredDescendant<ItemsControl>(pane, "RunspaceProgressList");
            var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(pane, "RunspaceProgressScroll");
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && list.ItemCount == 3 && scroll.IsFocused);
            var rows = list.Items.Cast<RunspaceProgressRow>().ToArray();
            Assert.Equal(["Deploy coastal relays", "Verify artifact", "Publish release notes"], rows.Select(row => row.Activity));
            Assert.Equal("42%  /  2m 45s left", rows[0].Measurement);
            Assert.Equal(12, rows[1].Indent.Left - rows[0].Indent.Left);
            Assert.Contains("under Deploy coastal relays", rows[1].Identity);
            Assert.Equal("Compare package digest", rows[1].Operation);
            Assert.True(rows[1].IsIndeterminate);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "runspace-progress-activities.png", shell.ContentRoot)));
            var popup = TopLevel.GetTopLevel(scroll)!;
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen && button.IsFocused);

            flyout.ShowAt(button);
            await Release("advance");
            await UiTestHost.WaitForAsync(() => list.ItemCount == 2 &&
                list.Items.OfType<RunspaceProgressRow>().Any(row => row.Activity == "Deploy coastal relays" && row.Percent == 92));
            Assert.True(flyout.IsOpen);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            Assert.NotSame(first, second);
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !button.IsEffectivelyVisible && list.ItemCount == 0);
            second.CommandText = $$"""
                $ProgressPreference = 'Continue'
                Write-Progress -Id 4 -Activity 'Independent process' -PercentComplete 13
                {{Wait("peer")}}
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => second.ProgressActivityCount == 1 && button.IsEffectivelyVisible);
            flyout.ShowAt(button);
            await UiTestHost.WaitForAsync(() => list.ItemCount == 1);
            Assert.Equal("Independent process", Assert.Single(list.Items.Cast<RunspaceProgressRow>()).Activity);

            vm.SelectedRunspace = first;
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen && list.ItemCount == 0);
            flyout.ShowAt(button);
            await UiTestHost.WaitForAsync(() => list.ItemCount == 2);
            await Release("finish");
            await UiTestHost.WaitForAsync(() => !first.IsBusy && !flyout.IsOpen && !button.IsEffectivelyVisible && list.ItemCount == 0);
            Assert.Contains("deployed", first.ResultRows.OfType<string>());
            Assert.True(second.IsBusy);
            Assert.Equal(13, second.ProgressPercent);
            vm.SelectedRunspace = second;
            await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible);
            flyout.ShowAt(button);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && list.ItemCount == 1);
            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !second.IsBusy && !flyout.IsOpen && !button.IsEffectivelyVisible && list.ItemCount == 0);

            string Wait(string step) => $"while (-not [IO.File]::Exists('{PathFor(step).Replace("'", "''", StringComparison.Ordinal)}')) " +
                "{ Start-Sleep -Milliseconds 25 }";
            string PathFor(string step) => Path.Combine(gates.FullName, step);
            Task Release(string step) => File.WriteAllTextAsync(PathFor(step), "", token);
        }
        finally { gates.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ShowsActiveProgressInItsRunspaceAndClearsBeforeExecutionFinishes()
    {
        var gates = Directory.CreateTempSubdirectory("psa-progress-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                shell.Window.Width = 800;
                shell.Window.Height = 700;
            });
            var token = TestContext.Current.CancellationToken;
            var first = Assert.Single(shell.ViewModel.Runspaces);
            var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var button = workspace.FindControl<Button>("RunspaceProgressButton")!;
            Assert.False(button.IsEffectivelyVisible);
            first.CommandText = $$"""
                $ProgressPreference = 'Continue'
                Start-Sleep -Milliseconds 80
                Write-Progress -Id 4 -Activity 'Build' -Status 'Compiling' -PercentComplete 37
                {{Wait(1)}}
                Write-Progress -Id 5 -ParentId 4 -Activity 'Downloading' -Status 'Waiting'
                {{Wait(2)}}
                Write-Progress -Id 5 -ParentId 4 -Activity 'Downloading' -Completed
                {{Wait(3)}}
                Write-Progress -Id 4 -Activity 'Build' -Completed
                {{Wait(4)}}
                'finished'
                """;
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            // A hidden button's template need not attach its content to the visual tree.
            await UiTestHost.WaitForAsync(() => first.IsBusy && button.IsEffectivelyVisible &&
                button.GetVisualDescendants().OfType<ProgressBar>().Any(bar =>
                    bar is { Name: "RunspaceProgressBar", IsEffectivelyVisible: true, Value: 37, Bounds.Width: > 0 }));
            var bar = UiTestHost.FindRequiredDescendant<ProgressBar>(button, "RunspaceProgressBar");
            Assert.False(bar.IsIndeterminate);
            Assert.True(bar.Bounds.Width > 0 && bar.Bounds.Height > 0);
            var slot = Assert.IsType<Grid>(bar.GetVisualParent());
            var barLeft = bar.TranslatePoint(default(Point), slot)!.Value.X;
            Assert.InRange(barLeft, 0, 1);
            Assert.InRange(barLeft + bar.Bounds.Width, slot.Bounds.Width - 1, slot.Bounds.Width + 1);
            Assert.Contains("37%", first.ProgressText, StringComparison.Ordinal);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "runspace-progress-compact.png", shell.ContentRoot)));

            await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedRunspace != first && !bar.IsEffectivelyVisible);
            await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.SelectedRunspace = first);
            await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && bar.Value == 37);

            await ReleaseAsync(1);
            await UiTestHost.WaitForAsync(() => bar.IsIndeterminate && first.ProgressText.Contains("Downloading", StringComparison.Ordinal));
            Assert.DoesNotContain("-1%", first.ProgressText, StringComparison.Ordinal);
            await ReleaseAsync(2);
            await UiTestHost.WaitForAsync(() => !bar.IsIndeterminate && bar.Value == 37);
            await ReleaseAsync(3);
            await UiTestHost.WaitForAsync(() => first.IsBusy && !bar.IsEffectivelyVisible);
            await ReleaseAsync(4);
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.OfType<string>().Contains("finished"));

            // Brief gaps isolate the transitions even when event delivery is coalesced.
            string Wait(int stage) => $"while (-not [System.IO.File]::Exists('{PathFor(stage).Replace("'", "''", StringComparison.Ordinal)}')) " +
                "{ Start-Sleep -Milliseconds 25 }; Start-Sleep -Milliseconds 60";
            string PathFor(int stage) => Path.Combine(gates.FullName, stage.ToString());
            Task ReleaseAsync(int stage) => File.WriteAllTextAsync(PathFor(stage), string.Empty, token);
        }
        finally
        {
            gates.Delete(recursive: true);
        }
    }
}
