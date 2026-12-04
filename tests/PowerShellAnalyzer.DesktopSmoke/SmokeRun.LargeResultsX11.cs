using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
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
        var keys = new X11ResultsInput(window);
        await VerifyLargeResultsPagingAsync(window, owner, runspace, SubmitAsync, keys);

        Stage("Reveal the final hierarchy row in the short, horizontally overflowing viewport");
        window.Height = window.MinHeight;
        runspace.IsHierarchicalResultsMode = true;
        await SubmitAsync("1..60 | ForEach-Object { [pscustomobject]@{ Relay = ('Relay {0:D2}' -f $_); Signal = -$_ } }", 60);
        var hierarchy = FindByName<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        await WaitUntilAsync(() => hierarchy.Rows?.Count == 60 && hierarchy.TryGetRow(0)?.TryGetCell(0) is { Bounds.Height: > 0 });
        hierarchy.Source!.Columns.SetColumnWidth(0, new GridLength(700));
        var scroll = FindByName<ScrollViewer>(hierarchy, "PART_ScrollViewer");
        await WaitUntilAsync(() => scroll.Extent.Width > scroll.Viewport.Width + 1 &&
            Math.Abs(window.ClientSize.Height - window.MinHeight) <= 1);
        Require(hierarchy.TryGetRow(0)!.TryGetCell(0)!.Focus(), "Could not focus the first hierarchy row.");
        await keys.SendAsync(Key.End, KeyModifiers.Control);
        await WaitUntilAsync(() => hierarchy.RowSelection?.SelectedIndex == new IndexPath(59) &&
            runspace.CurrentInspectorSnapshot?.SummaryEntries.Any(entry => entry is { Name: "Relay", Value: "Relay 60" }) == true);
        MeasureResultsScrollTracks(window, hierarchy, "HierarchyScrollTracks");
        await CaptureAsync(window, "x11-hierarchy-keyboard-end.png");

        async Task SubmitAsync(string script, int expectedRows)
        {
            var input = FindById<TextBox>(window, "PsaConsoleInput");
            var revision = runspace.ExecutionRevision;
            Peer<IValueProvider>(input).SetValue(script);
            var run = FindById<Button>(window, "PsaConsoleRun");
            await WaitUntilAsync(() => run.IsEffectivelyEnabled);
            Invoke(run);
            await WaitUntilAsync(() => !runspace.IsBusy && runspace.ExecutionRevision > revision &&
                runspace.ResultRows.Count == expectedRows, () => $"Expected {expectedRows} live results, got {runspace.ResultRows.Count}.");
        }
    }

    private void MeasureResultsScrollTracks(MainWindow window, TreeDataGrid grid, string reportKey)
    {
        var viewport = grid.RowsPresenter!.FindAncestorOfType<ScrollContentPresenter>()!;
        var scroll = viewport.FindAncestorOfType<ScrollViewer>()!;
        var horizontal = FindByName<ScrollBar>(scroll, "PART_HorizontalScrollBar");
        var vertical = FindByName<ScrollBar>(scroll, "PART_VerticalScrollBar");
        if (!grid.TryGetRow(window.FocusManager!.GetFocusedElement() as Control, out var terminalRow))
            throw new InvalidOperationException("The final Results row lost focus.");
        var viewportEnd = viewport.TranslatePoint(new Point(viewport.Bounds.Width, viewport.Bounds.Height), scroll)!.Value;
        var rowEnd = terminalRow.TranslatePoint(new Point(0, terminalRow.Bounds.Height), scroll)!.Value.Y;
        var trackTop = horizontal.TranslatePoint(default, scroll)!.Value.Y;
        var trackLeft = vertical.TranslatePoint(default, scroll)!.Value.X;
        _report[reportKey] = new { ViewportBottom = viewportEnd.Y, HorizontalTrackTop = trackTop, LastRowBottom = rowEnd,
            ViewportRight = viewportEnd.X, VerticalTrackLeft = trackLeft };
        Require(viewportEnd.Y <= trackTop + 0.5 && rowEnd <= trackTop + 0.5 && rowEnd >= trackTop - 1 &&
            viewportEnd.X <= trackLeft + 0.5, "A scroll track overlaps the Results viewport or clips the final row.");
    }

    private sealed class X11ResultsInput(MainWindow window)
    {
        private readonly string _windowId = window.TryGetPlatformHandle()!.Handle.ToInt64().ToString(CultureInfo.InvariantCulture);

        internal async Task SendAsync(Key key, KeyModifiers modifiers)
        {
            var keys = (key, modifiers) switch
            {
                (Key.PageDown, KeyModifiers.None) => "Next",
                (Key.Right, KeyModifiers.None) => "Right",
                (Key.End, KeyModifiers.Control) => "ctrl+End",
                (Key.C, KeyModifiers.Control | KeyModifiers.Shift) => "ctrl+shift+c",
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
