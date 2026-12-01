using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task OwnedWatchFiltersPreserveCapturesAndOnlyEvalAllRunsHiddenExpressions()
    {
        using var files = new ScriptFile("$station = 'North relay'\n$state = 'Online'\n'script complete'\n");
        var witness = files.ReleasePath.Replace("'", "''", StringComparison.Ordinal);
        var manualExpression = $"$([System.IO.File]::WriteAllText('{witness}', 'evaluated'); 42)";
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var watchTab = Button(window, "OwnedDebugWatchTab");
        var expression = window.FindControl<TextBox>("OwnedDebugWatchExpression")!;
        var grid = window.FindControl<DataGrid>("OwnedDebugWatches")!;
        var count = window.FindControl<TextBlock>("OwnedDebugWatchFilterCount")!;
        var empty = window.FindControl<TextBlock>("OwnedDebugWatchNoMatches")!;
        var filter = window.FindControl<TextBox>("OwnedDebugWatchFilterInput")!;
        var filterToggle = window.FindControl<ToggleButton>("OwnedDebugWatchFilterToggle")!;
        var pinnedToggle = window.FindControl<ToggleButton>("OwnedDebugPinnedOnlyToggle")!;
        var pin = Button(window, "OwnedDebugPinWatch");
        var all = Button(window, "OwnedDebugEvaluateAllWatches");
        await UiTestHost.WaitForAsync(() => watchTab.Bounds.Width > 0);
        Click(window, watchTab);
        await UiTestHost.WaitForAsync(() => expression.IsFocused);
        Add(manualExpression);
        Add("$state");
        Add("$station");
        var (manual, state, station) = (debugger.Watches[0], debugger.Watches[1], debugger.Watches[2]);
        Click(window, pin);
        Click(window, Button(window, "OwnedDebugLaunch"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && manual.State == "Manual only");
        await Step(() => station.Value == "North relay");
        await Step(() => state.Value == "Online");

        Click(window, pinnedToggle);
        Assert.True(pinnedToggle.IsChecked);
        Assert.Same(station, Assert.Single(debugger.VisibleWatches));
        Assert.Same(station, grid.SelectedItem);
        Assert.Equal("1 of 3", count.Text);
        Assert.False(filter.IsEffectivelyVisible);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(watchTab.TranslatePoint(new(watchTab.Bounds.Width, 0), window)!.Value.X <
            filterToggle.TranslatePoint(default, window)!.Value.X);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-watch-pinned-only-640.png", shell.ContentRoot)));

        Assert.True(grid.Focus());
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(filter.IsFocused);
        Assert.True(filterToggle.IsChecked);
        window.KeyTextInput("unmatched");
        Assert.Equal("0 of 3", count.Text);
        Assert.Empty(debugger.VisibleWatches);
        Assert.Null(debugger.SelectedWatch);
        Assert.Null(grid.SelectedItem);
        Assert.True(empty.IsEffectivelyVisible);
        Assert.False(Button(window, "OwnedDebugEvaluateWatch").IsEffectivelyEnabled);
        Assert.False(Button(window, "OwnedDebugRemoveWatch").IsEffectivelyEnabled);
        Assert.True(all.IsEffectivelyEnabled);
        Assert.False(File.Exists(files.ReleasePath));
        Assert.Equal("Manual only", manual.State);
        Assert.Equal("North relay", station.Value);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-watch-filter-640.png", shell.ContentRoot)));

        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Empty(filter.Text!);
        Assert.True(filter.IsFocused);
        Assert.Null(grid.SelectedItem);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Same(station, grid.SelectedItem);
        Press(window, Key.F2, PhysicalKey.F2);
        Assert.True(debugger.IsEditingWatch);
        Assert.False(filterToggle.IsEffectivelyEnabled);
        Assert.False(pinnedToggle.IsEffectivelyEnabled);
        Assert.False(filter.IsEffectivelyEnabled);
        window.KeyTextInput("$discarded");
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(debugger.IsEditingWatch);
        Assert.Equal("$station", station.Expression);

        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Meta);
        Assert.True(filter.IsFocused);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(filter.IsEffectivelyVisible);
        Assert.True(filterToggle.IsFocused);
        Assert.True(pinnedToggle.IsChecked);
        Assert.Same(station, grid.SelectedItem);
        Click(window, all);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && manual.State == "Evaluated" && station.State == "Evaluated");
        Assert.Equal("evaluated", await File.ReadAllTextAsync(files.ReleasePath, TestContext.Current.CancellationToken));
        Assert.Equal("42", manual.Value);
        Assert.Equal("Evaluated", state.State);
        Assert.Same(station, grid.SelectedItem);

        Click(window, pin);
        Assert.False(station.IsPinned);
        Assert.True(pinnedToggle.IsChecked);
        Assert.Empty(debugger.VisibleWatches);
        Assert.Null(grid.SelectedItem);
        Click(window, filterToggle);
        Assert.True(filter.IsFocused);
        window.KeyTextInput("owner");
        Add("$owner");
        Assert.False(pinnedToggle.IsChecked);
        Assert.Equal("owner", filter.Text);
        Assert.Same(Assert.Single(debugger.VisibleWatches), grid.SelectedItem);
        Assert.Equal("$owner", debugger.SelectedWatch!.Expression);
        Assert.Equal("1 of 4", count.Text);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("script complete", debugger.Output);

        void Add(string text)
        {
            Assert.True(expression.Focus());
            window.KeyTextInput(text);
            Press(window, Key.Enter, PhysicalKey.Enter);
        }

        async Task Step(Func<bool> captured)
        {
            var before = debugger.StopId;
            Click(window, Button(window, "OwnedDebugStepOver"));
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != before && captured());
        }
    }
}
