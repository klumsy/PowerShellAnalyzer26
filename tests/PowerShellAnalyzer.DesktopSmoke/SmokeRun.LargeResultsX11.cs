using System.Diagnostics;
using System.Globalization;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyLargeResultsX11Async(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        Require(window.TryGetPlatformHandle() is { HandleDescriptor: "XID" }, "The large Results replay requires an X11 window.");
        window.Width = 980;
        window.Height = 660;
        window.Activate();
        await WaitUntilAsync(() => window.IsActive && !runspace.IsStartingProfile && !runspace.IsBusy);
        _report["Input"] = "X11 XTEST keyboard through xdotool; automation peers for pipeline and grid setup only";
        var keys = new X11WorkbenchInput(window);
        await VerifyNativeWorkbenchMenusAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");
        await VerifyLargeResultsPagingAsync(window, owner, runspace, SubmitAsync, keys);

        await VerifyShortHierarchyResultsAsync(window, runspace, SubmitAsync, keys);
        await VerifyProviderTreeKeyboardAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");
        await VerifyNativeAuthoringAndHierarchyAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");
        await VerifyNativeAssignedSurveyAndInspectorAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");
        await VerifyNativeWorkspaceRestartAsync("x11");

        async Task SubmitAsync(string script, int expectedRows)
        {
            var input = FindById<TextBox>(window, "PsaConsoleInput");
            var revision = runspace.ExecutionRevision;
            Peer<IValueProvider>(input).SetValue(script);
            var run = FindById<Button>(window, "PsaConsoleRun");
            await WaitUntilAsync(() => run.IsEffectivelyEnabled);
            Invoke(run);
            await WaitUntilAsync(() => !runspace.IsBusy && runspace.ExecutionRevision > revision &&
                runspace.ResultRows.Count == expectedRows, () => $"Expected {expectedRows} live results after revision {revision}; " +
                $"got {runspace.ResultRows.Count} at revision {runspace.ExecutionRevision}. Status: {runspace.StatusText}");
        }
    }

    private sealed class X11WorkbenchInput(MainWindow window)
    {
        private readonly string _windowId = window.TryGetPlatformHandle()!.Handle.ToInt64().ToString(CultureInfo.InvariantCulture);

        internal async Task SendAsync(Key key, KeyModifiers modifiers)
        {
            var keys = (key, modifiers) switch
            {
                (Key.PageDown, KeyModifiers.None) => "Next",
                (Key.Enter, KeyModifiers.None) => "Return",
                (Key.Right, KeyModifiers.None) => "Right",
                (Key.Down, KeyModifiers.None) => "Down",
                (Key.Escape, KeyModifiers.None) => "Escape",
                (Key.End, KeyModifiers.Control) => "ctrl+End",
                (Key.Home, KeyModifiers.Control) => "ctrl+Home",
                (Key.C, KeyModifiers.Control) => "ctrl+c",
                (Key.C, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+c",
                (Key.Space, KeyModifiers.Control) => "ctrl+space",
                (Key.Space, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+space",
                (Key.Tab, KeyModifiers.None) => "Tab",
                (Key.Tab, KeyModifiers.Control) => "ctrl+Tab",
                (Key.F10, KeyModifiers.Shift) => "shift+F10",
                (Key.F12, KeyModifiers.Alt) => "alt+F12",
                (Key.F4, KeyModifiers.Alt) => "alt+F4",
                (Key.G, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+g",
                (Key.OemMinus, KeyModifiers.Control) => "ctrl+minus",
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            var focus = await RunAsync("getwindowfocus");
            Require(window.IsActive && focus.Trim() == _windowId, $"X11 focus left the test window before {keys}.");
            Console.WriteLine($"X11 {_windowId}: {keys}");
            await RunAsync("key", "--clearmodifiers", keys);
        }

        private static async Task<string> RunAsync(params string[] arguments)
        {
            var start = new ProcessStartInfo("xdotool") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start xdotool.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                Require(process.ExitCode == 0, $"xdotool {arguments[0]} failed: {await error}");
                return await output;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                if (!process.HasExited) process.Kill();
                throw new TimeoutException($"xdotool {arguments[0]} did not finish.");
            }
        }
    }
}
