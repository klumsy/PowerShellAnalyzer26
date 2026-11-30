using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptDebuggerPauseUiTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RunningPrivateScriptPausesAtItsNextStatementOrClearsPendingAtTheEnd(bool detach, bool finalStatement)
    {
        using var gate = new DebuggerPauseTestGate();
        var directory = Directory.CreateTempSubdirectory("psa-owned-pause-ui");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(directory.FullName, "Owned pause.ps1");
            var text = finalStatement ? $"{gate.Call}\n" : $"{gate.Call}\nWrite-Output 'after gate'\nWrite-Output 'completed tail'\n";
            await File.WriteAllTextAsync(path, text, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var original = Assert.Single(shell.ViewModel.Runspaces);
            await shell.ViewModel.OpenDocumentFromPathAsync(path, token);
            shell.Window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
            var pause = window.FindControl<Button>("OwnedDebugPause");
            Assert.NotNull(pause);
            Assert.False(pause.IsEnabled);
            Press("OwnedDebugLaunch");
            await UiTestHost.WaitForAsync(() => debugger.CanResume);
            var entry = debugger.StopId;
            Assert.False(pause.IsEnabled);
            Press("OwnedDebugContinue");
            try
            {
                await gate.Entered.WaitAsync(TimeSpan.FromSeconds(8), token);
                await UiTestHost.WaitForAsync(() => pause.IsEnabled && debugger.StopId is null);
                Press("OwnedDebugPause");
                await UiTestHost.WaitForAsync(() => debugger.Status == "Pause pending");
                Assert.False(pause.IsEnabled);
                Assert.False(debugger.CanResume);
                Assert.DoesNotContain("after gate", debugger.Output);
                Assert.Same(original, shell.ViewModel.SelectedRunspace);
                if (detach)
                {
                    Press("OwnedDebugDetach");
                    await UiTestHost.WaitForAsync(() => debugger.Status == "Detached");
                    Assert.Null(debugger.StopId);
                }
                else if (!finalStatement)
                {
                    Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-pause-pending.png", shell.ContentRoot)));
                }
            }
            finally
            {
                gate.Release();
            }

            if (!detach && !finalStatement)
            {
                await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
                Assert.StartsWith("Owned pause.ps1:2:", debugger.Location);
                Assert.Contains("Pause requested", debugger.Notice);
                Assert.DoesNotContain("after gate", debugger.Output);
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-paused-next-statement.png", shell.ContentRoot)));
                Press("OwnedDebugContinue");
            }

            await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
            if (!finalStatement)
            {
                Assert.Contains("completed tail", debugger.Output);
                Assert.Contains("after gate", debugger.Output);
            }
            Assert.False(pause.IsEnabled);
            Assert.Null(debugger.StopId);
            Assert.Same(original, Assert.Single(shell.ViewModel.Runspaces));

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
