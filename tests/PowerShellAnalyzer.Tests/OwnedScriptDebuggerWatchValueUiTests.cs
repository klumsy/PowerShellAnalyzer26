using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task PrivateWatchHistoryRetainsSteppedValuesAfterTheRunEnds()
    {
        using var files = new ScriptFile("$reading = 'Queued'\n$reading = 'Nominal'\n'work complete'\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var (window, debugger) = OpenOwned(shell.Window);
        var grid = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        var tab = Button(window, "OwnedDebugWatchTab");
        await UiTestHost.WaitForAsync(() => tab.IsEffectivelyVisible && tab.Bounds.Width > 0);
        Click(window, tab);
        var input = window.FindControl<TextBox>("OwnedDebugWatchExpression")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("$reading");
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        var watch = Assert.Single(debugger.Watches);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && watch is { State: "Stored", Value: "Queued" });
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && watch is { State: "Stored", Value: "Nominal" });
        await debugger.ResumeAsync(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        var output = debugger.Output;
        Assert.True(grid.Focus());
        PressWatchKey(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => grid.ContextMenu?.IsOpen == true);
        ClickWatchPopupControl(grid.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Value History...")));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DebuggerWatchHistoryWindow>().Any(dialog => dialog.IsVisible));
        var history = Assert.Single(window.OwnedWindows.OfType<DebuggerWatchHistoryWindow>());
        var rows = history.FindControl<DataGrid>("WatchHistoryGrid")!.ItemsSource.Cast<DebuggerWatchHistoryRow>().Take(2).ToArray();
        Assert.Equal(["Nominal", "Queued"], rows.Select(row => row.Value));
        Assert.NotEqual(rows[0].Point, rows[1].Point);
        Assert.All(rows, row => Assert.Equal("Stored", row.Source));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(history, "owned-debugger-watch-history.png", shell.ContentRoot)));
        history.Close();
        Assert.Null(debugger.StopId);
        Assert.Equal(output, debugger.Output);
    }

    [AvaloniaFact]
    public async Task PrivateWatchViewerReadsAndCopiesTheRealMultilineCaptureAndRetainedPin()
    {
        const string value = "North relay\n  Status: ready\n  Signal: 86%\n  Queue: 3 requests";
        const string source = "$report = \"North relay`n  Status: ready`n  Signal: 86%`n  Queue: 3 requests\"\n'work complete'\n";
        using var files = new ScriptFile(source);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var grid = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        var watchTab = Button(window, "OwnedDebugWatchTab");
        await UiTestHost.WaitForAsync(() => watchTab.IsEffectivelyVisible && watchTab.Bounds.Width > 0);
        Click(window, watchTab);
        var input = window.FindControl<TextBox>("OwnedDebugWatchExpression")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("$report");
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        var watch = Assert.Single(debugger.Watches);
        await UiTestHost.WaitForAsync(() => Button(window, "OwnedDebugPinWatch").IsEffectivelyEnabled);
        Click(window, Button(window, "OwnedDebugPinWatch"));
        Assert.True(watch.IsPinned);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry && watch is { State: "Stored", Value: value });
        var stopped = debugger.StopId;
        var before = debugger.Output;
        Assert.DoesNotContain('\n', watch.ValuePreview);

        var flyout = Assert.IsType<Flyout>(window.Resources["OwnedDebugWatchValueFlyout"]);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        Assert.True(grid.Focus());
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        var box = await AwaitWatchViewerAsync(flyout, content);
        Assert.Equal(value, box.Text);
        Assert.True(box.IsReadOnly);
        Assert.Equal("Captured Watch Value", Header("OwnedDebugWatchValueCaption").Text);
        Assert.Contains($"stop {stopped}", Header("OwnedDebugWatchValueSource").Text);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(new Rect(window.ClientSize).Inflate(1).Contains(new Rect(content.TranslatePoint(default, window)!.Value, content.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-value-640.png", shell.ContentRoot)));

        var copy = UiTestHost.FindRequiredDescendant<Button>(content, "OwnedDebugCopyWatchValue");
        var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(content));
        Assert.True(copy.Focus());
        PressWatchKey(popup, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        Assert.Equal(value, await window.Clipboard!.TryGetTextAsync());
        PressWatchKey(popup, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && grid.IsKeyboardFocusWithin);
        Assert.Equal(stopped, debugger.StopId);
        Assert.Equal(before, debugger.Output);

        PressWatchKey(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var action = await AwaitWatchViewerMenuAsync(grid);
        ClickWatchPopupControl(action);
        box = await AwaitWatchViewerAsync(flyout, content);
        Assert.Equal(value, box.Text);
        await debugger.ResumeAsync(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && debugger.Status == "Completed");
        Assert.Contains("work complete", debugger.Output);
        Assert.Equal("Last value", watch.State);
        Assert.True(grid.Focus());
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(value, (await AwaitWatchViewerAsync(flyout, content)).Text);
        Assert.Equal("Last Captured Watch Value", Header("OwnedDebugWatchValueCaption").Text);
        Assert.Contains($"stop {stopped}", Header("OwnedDebugWatchValueSource").Text);
        Assert.Equal("No frame", Header("OwnedDebugWatchValueNotice").Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-last-value-640.png", shell.ContentRoot)));
        ClickWatchPopupControl(UiTestHost.FindRequiredDescendant<Button>(content, "OwnedDebugCloseWatchValue"));
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        Assert.True(input.Focus());
        var row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), candidate => ReferenceEquals(candidate.DataContext, watch));
        var rightClick = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(rightClick, MouseButton.Right);
        window.MouseUp(rightClick, MouseButton.Right);
        ClickWatchPopupControl(await AwaitWatchViewerMenuAsync(grid));
        Assert.Equal(value, (await AwaitWatchViewerAsync(flyout, content)).Text);

        TextBlock Header(string name) => UiTestHost.FindRequiredDescendant<TextBlock>(content, name);
    }

    [AvaloniaFact]
    public async Task PrivateWatchViewerRetiresOnFrameChangeAndNeverEvaluatesOrCopiesAFormerCapture()
    {
        using var files = new ScriptFile("'entry'\n'caller'\n");
        var callerRead = new TaskCompletionSource<OwnedDebuggerWatchValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<(int Frame, DebuggerWatchEvaluationMode Mode)>();
        var launcher = new ControlledLauncher
        {
            ReadWatch = (_, frame, _, mode, _) =>
            {
                requests.Add((frame, mode));
                return frame == 0 ? Task.FromResult<OwnedDebuggerWatchValue?>(new("first\nsecond", OwnedDebuggerWatchValueKind.Value)) :
                    callerRead.Task;
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.IsWatchPaneOpen = true;
        debugger.WatchExpression = "$reading";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var watch = Assert.Single(debugger.Watches);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 2, 1, "", []) { HasVerifiedLocalScope = true };
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 52 });
        var grid = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        await UiTestHost.WaitForAsync(() => watch.State == "Stored" && grid.IsEffectivelyVisible);
        Assert.True(grid.Focus());
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        var flyout = Assert.IsType<Flyout>(window.Resources["OwnedDebugWatchValueFlyout"]);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        await AwaitWatchViewerAsync(flyout, content);
        var copy = UiTestHost.FindRequiredDescendant<Button>(content, "OwnedDebugCopyWatchValue");
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("not overwritten");
        window.FindControl<DataGrid>("OwnedDebugFrames")!.SelectedItem = debugger.Frames.Single(frame => frame.Index == 1);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && watch.State == "Last value");
        copy.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.Equal("not overwritten", await clipboard.TryGetTextAsync());

        Assert.True(grid.Focus());
        PressWatchKey(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var oldAction = await AwaitWatchViewerMenuAsync(grid);
        var errorText = "caller error\n" + string.Join('\n', Enumerable.Range(1, 24).Select(index => $"detail {index}"));
        callerRead.SetResult(new(errorText, OwnedDebuggerWatchValueKind.Error));
        await UiTestHost.WaitForAsync(() => watch.Details.Contains("caller error", StringComparison.Ordinal));
        oldAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        grid.ContextMenu?.Close();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.False(flyout.IsOpen);

        Assert.True(grid.Focus());
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal("first\nsecond", (await AwaitWatchViewerAsync(flyout, content)).Text);
        Assert.Contains("Error: caller error", UiTestHost.FindRequiredDescendant<TextBlock>(content, "OwnedDebugWatchValueNotice").Text);
        debugger.ToggleWatchPin();
        Assert.False(flyout.IsOpen);
        Assert.True(grid.Focus());
        PressWatchKey(window, Key.Enter, PhysicalKey.Enter);
        var errorBox = await AwaitWatchViewerAsync(flyout, content);
        Assert.Equal(errorText, errorBox.Text);
        await UiTestHost.WaitForAsync(() => errorBox.GetVisualDescendants().OfType<ScrollViewer>()
            .Any(scroll => scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height));
        Assert.Equal("Watch Error", UiTestHost.FindRequiredDescendant<TextBlock>(content, "OwnedDebugWatchValueCaption").Text);
        Assert.False(UiTestHost.FindRequiredDescendant<TextBlock>(content, "OwnedDebugWatchValueSource").IsEffectivelyVisible);
        debugger.IsWatchPaneOpen = false;
        Assert.False(flyout.IsOpen);
        Assert.Equal(new[] { (0, DebuggerWatchEvaluationMode.Automatic), (1, DebuggerWatchEvaluationMode.Automatic) }, requests);
        Assert.Equal(52, debugger.StopId);
    }

    private static async Task<TextBox> AwaitWatchViewerAsync(Flyout flyout, Control content)
    {
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        var box = UiTestHost.FindRequiredDescendant<TextBox>(content, "OwnedDebugCapturedWatchValue");
        await UiTestHost.WaitForAsync(() => box.IsFocused && box.Bounds.Width > 0);
        return box;
    }

    private static async Task<MenuItem> AwaitWatchViewerMenuAsync(DataGrid grid)
    {
        MenuItem? item = null;
        await UiTestHost.WaitForAsync(() => grid.ContextMenu is { IsOpen: true } menu &&
            (item = menu.Items.OfType<MenuItem>().SingleOrDefault(action => Equals(action.Header, "View Captured Value"))) is { Bounds.Width: > 0 });
        return item!;
    }

    private static void ClickWatchPopupControl(Control item)
    {
        var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item));
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
    }
}
