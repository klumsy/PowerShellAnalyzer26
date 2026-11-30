using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.Tests;

public sealed class RunspaceProgressUiTests
{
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
            var bar = UiTestHost.FindRequiredDescendant<ProgressBar>(shell.Window, "RunspaceProgressBar");
            Assert.False(bar.IsEffectivelyVisible);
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
            await UiTestHost.WaitForAsync(() => first.IsBusy && bar.IsEffectivelyVisible && bar.Value == 37);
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
