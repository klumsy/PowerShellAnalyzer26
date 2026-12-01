using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptDebuggerStopUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopOrShiftF5InterruptsTheRunningPrivateScriptWithoutClosingTheWindow(bool pendingPause)
    {
        using var gate = new DebuggerPauseTestGate();
        var directory = Directory.CreateTempSubdirectory("psa-owned-running-stop-ui");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(directory.FullName, "Owned running stop.ps1");
            var source = $"Write-Output 'private run began'\n{gate.Call}\nWrite-Output 'private tail ran'\n";
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var original = Assert.Single(shell.ViewModel.Runspaces);
            await shell.ViewModel.OpenDocumentFromPathAsync(path, token);
            shell.Window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
            var stop = window.FindControl<Button>("OwnedDebugStop")!;
            Assert.False(stop.IsEnabled);
            Press("OwnedDebugLaunch");
            await UiTestHost.WaitForAsync(() => debugger.CanResume && stop.IsEnabled);
            Press("OwnedDebugContinue");
            try
            {
                await gate.Entered.WaitAsync(TimeSpan.FromSeconds(8), token);
                await UiTestHost.WaitForAsync(() => debugger.Status == "Running" && stop.IsEnabled);
                Assert.Null(debugger.StopId);
                if (pendingPause)
                {
                    Press("OwnedDebugPause");
                    await UiTestHost.WaitForAsync(() => debugger.Status == "Pause pending" && stop.IsEnabled);
                    window.KeyPress(Key.F5, RawInputModifiers.Shift, PhysicalKey.F5, null);
                }
                else
                {
                    Press("OwnedDebugStop");
                }
                await UiTestHost.WaitForAsync(() => debugger.Status == "Stopping" && !stop.IsEnabled);
                Assert.False(debugger.CanPause);
                Assert.False(debugger.CanDetach);
                if (pendingPause)
                {
                    Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-stopping-640.png", shell.ContentRoot)));
                }
            }
            finally
            {
                gate.Release();
            }

            await UiTestHost.WaitForAsync(() => debugger.Status == "Stopped");
            Assert.True(window.IsVisible);
            Assert.False(stop.IsEnabled);
            Assert.Contains("private run began", debugger.Output);
            Assert.DoesNotContain("private tail ran", debugger.Output);
            Assert.Same(original, Assert.Single(shell.ViewModel.Runspaces));
            Assert.Same(original, shell.ViewModel.SelectedRunspace);
            Assert.False(original.IsBusy);
            Assert.DoesNotContain(original.TranscriptBlocks, block => block.HasCommandText);
            Assert.Equal(source, await File.ReadAllTextAsync(path, token));

            void Press(string name)
            {
                Assert.True(window.FindControl<Button>(name)!.Focus(NavigationMethod.Tab));
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
