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
        await VerifyNativeSourceToolsAsync(window, owner, runspace, "x11", X11WorkbenchInput.WaitForInputAsync,
            X11WorkbenchInput.SendAsync, X11WorkbenchInput.TypeAsync);
        await VerifyNativeRecentAuthoringAsync(window, owner, runspace, "x11", X11WorkbenchInput.WaitForInputAsync, X11WorkbenchInput.SendAsync);
        await VerifyNativeKeptResultsFilterAsync(window, runspace, SubmitAsync, "x11", X11WorkbenchInput.WaitForInputAsync,
            X11WorkbenchInput.SendAsync, X11WorkbenchInput.TypeAsync);
        await VerifyNativeCapturedResultsAsync(window, owner, runspace, SubmitAsync, "x11", X11WorkbenchInput.WaitForInputAsync, X11WorkbenchInput.SendAsync);
        await VerifyNativeQuickHistoryAsync(window, runspace, SubmitAsync, "x11", X11WorkbenchInput.WaitForInputAsync,
            X11WorkbenchInput.SendAsync, X11WorkbenchInput.TypeAsync, X11WorkbenchInput.HoldEnterAsync);
        await VerifyNativeWorkbenchMenusAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");
        await VerifyLargeResultsPagingAsync(window, owner, runspace, SubmitAsync, keys);

        await VerifyShortHierarchyResultsAsync(window, runspace, SubmitAsync, keys);
        await VerifyProviderTreeKeyboardAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");
        await VerifyNativeAuthoringAndHierarchyAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");
        await VerifyNativeAssignedSurveyAndInspectorAsync(window, owner, runspace, SubmitAsync, keys.SendAsync, "x11");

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

    private sealed class X11WorkbenchInput(Window window)
    {
        internal Task SendAsync(Key key, KeyModifiers modifiers) => SendAsync(window, key, modifiers);

        internal static async Task SendAsync(Window target, Key key, KeyModifiers modifiers)
        {
            var keys = (key, modifiers) switch
            {
                (Key.PageDown, KeyModifiers.None) => "Next",
                (Key.Enter, KeyModifiers.None) => "Return",
                (Key.Right, KeyModifiers.None) => "Right",
                (Key.Right, KeyModifiers.Alt) => "alt+Right",
                (Key.Space, KeyModifiers.None) => "space",
                (Key.Down, KeyModifiers.None) => "Down",
                (Key.Escape, KeyModifiers.None) => "Escape",
                (Key.End, KeyModifiers.Control) => "ctrl+End",
                (Key.Home, KeyModifiers.Control) => "ctrl+Home",
                (Key.C, KeyModifiers.Control) => "ctrl+c",
                (Key.C, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+c",
                (Key.Back, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+BackSpace",
                (Key.Space, KeyModifiers.Control) => "ctrl+space",
                (Key.Space, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+space",
                (Key.Tab, KeyModifiers.None) => "Tab",
                (Key.Tab, KeyModifiers.Control) => "ctrl+Tab",
                (Key.Tab, KeyModifiers.Shift) => "shift+Tab",
                (Key.F1, KeyModifiers.None) => "F1",
                (Key.F10, KeyModifiers.Shift) => "shift+F10",
                (Key.F12, KeyModifiers.Alt) => "alt+F12",
                (Key.F12, KeyModifiers.Shift) => "shift+F12",
                (Key.F4, KeyModifiers.Alt) => "alt+F4",
                (Key.G, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+g",
                (Key.P, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+p",
                (Key.R, KeyModifiers.Control) => "ctrl+r",
                (Key.OemMinus, KeyModifiers.Control) => "ctrl+minus",
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            var id = await RequireFocusAsync(target, keys);
            Console.WriteLine($"X11 {id}: {keys}");
            await RunAsync("key", "--clearmodifiers", keys);
        }

        internal static async Task TypeAsync(Window target, string value)
        {
            await RequireFocusAsync(target, "typing into a test window");
            await RunAsync("type", "--clearmodifiers", "--delay", "2", "--", value);
        }

        internal static async Task HoldEnterAsync(Window target)
        {
            await RequireFocusAsync(target, "holding Return for history recall");
            await RunAsync("keydown", "Return");
            try { await Task.Delay(800); }
            finally { await RunAsync("keyup", "Return"); }
        }

        private static async Task<string> RequireFocusAsync(Window target, string action)
        {
            var id = Xid(target);
            var focus = (await RunAsync("getwindowfocus")).Trim();
            Require(target.IsVisible && focus == id,
                $"X11 target '{target.Title}' ({id}) is not ready before {action}: visible={target.IsVisible}, focus={focus}.");
            return id;
        }

        internal static async Task WaitForInputAsync(Window target)
        {
            var id = Xid(target);
            var timer = Stopwatch.StartNew();
            string focus;
            do
            {
                focus = (await RunAsync("getwindowfocus")).Trim();
                if (target.IsVisible && focus == id) return;
                await Task.Delay(50);
            } while (timer.Elapsed < TimeSpan.FromSeconds(5));
            throw new TimeoutException($"X11 focus remained on {focus}, not '{target.Title}' ({id}); Avalonia active={target.IsActive}.");
        }

        private static string Xid(Window target)
        {
            var handle = target.TryGetPlatformHandle();
            Require(handle is { HandleDescriptor: "XID" }, $"'{target.Title}' does not have an X11 window.");
            return handle!.Handle.ToInt64().ToString(CultureInfo.InvariantCulture);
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
