using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class TraceResultsUiTests
{
    [AvaloniaFact]
    public async Task TraceFilterKeepsMatchingSelectionAndNeverRetargetsHiddenActions()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 560;
        window.SetSidebarPaneWidth(640);
        window.SetInspectorPaneWidth(640);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var path = Path.Combine(shell.ContentRoot, "stations.ps1");
        runspace.RecordTracepointHit(Capture(1, "North yard", "Healthy"));
        runspace.RecordTracepointHit(Capture(2, "South yard", "Degraded"));
        var north = runspace.TraceCaptures[0];
        var south = runspace.TraceCaptures[1];
        await ToggleTraceAsync(shell);
        var view = FindView(shell);
        var workspace = view.FindAncestorOfType<RunspaceWorkspaceView>()!;
        var filter = workspace.FindControl<TextBox>("TraceFilterInput")!;
        var clear = workspace.FindControl<Button>("TraceFilterClear")!;
        Assert.NotNull(filter);
        var summary = workspace.FindControl<TextBlock>("TraceExplorerSummary")!;
        var toggle = workspace.FindControl<ToggleButton>("TraceResultsToggle")!;
        var hits = view.FindControl<DataGrid>("TraceCaptureGrid")!;
        var source = view.FindControl<Button>("TraceCompactGoToSource")!;
        await UiTestHost.WaitForAsync(() => hits.IsEffectivelyVisible && ReferenceEquals(hits.SelectedItem, north));
        Assert.True(hits.Focus());
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(filter.IsFocused);
        window.KeyTextInput("NORTH stations.ps1");
        await UiTestHost.WaitForAsync(() => summary.Text == "1 of 2 captures shown");
        Assert.Same(north, hits.SelectedItem);
        Assert.Same(north, runspace.SelectedTraceCapture);
        Assert.True(source.IsEffectivelyEnabled);
        Assert.True((filter.TranslatePoint(default, toggle)?.X ?? 1) + filter.Bounds.Width <= 0);
        Assert.InRange(filter.Bounds.Width, 84, 280);
        Assert.True(clear.IsEffectivelyVisible);
        Assert.True(new Rect(filter.Bounds.Size).Contains(new Rect(clear.TranslatePoint(default, filter)!.Value, clear.Bounds.Size)));
        var clearPoint = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2), window)!.Value;
        window.MouseMove(clearPoint);
        window.MouseDown(clearPoint, MouseButton.Left);
        window.MouseUp(clearPoint, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => filter.IsFocused && !clear.IsEffectivelyVisible &&
            hits.ItemsSource!.Cast<object>().Count() == 2);
        Assert.Same(north, runspace.SelectedTraceCapture);

        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        window.KeyTextInput("south degraded");
        await UiTestHost.WaitForAsync(() => hits.ItemsSource!.Cast<object>().SequenceEqual([south]));
        Assert.Null(hits.SelectedItem);
        Assert.Null(runspace.SelectedTraceCapture);
        Assert.False(source.IsEffectivelyEnabled);
        runspace.RecordTracepointHit(Capture(3, "Other yard", "Healthy"));
        await UiTestHost.WaitForAsync(() => summary.Text == "1 of 3 captures shown");
        Assert.Null(hits.SelectedItem);
        Assert.Null(runspace.SelectedTraceCapture);
        runspace.RecordTracepointHit(Capture(4, "South entrance", "Degraded"));
        await UiTestHost.WaitForAsync(() => summary.Text == "2 of 4 captures shown");
        Assert.Null(hits.SelectedItem);
        Assert.Null(runspace.SelectedTraceCapture);

        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => hits.IsKeyboardFocusWithin && ReferenceEquals(hits.SelectedItem, south));
        var clipboard = window.Clipboard!;
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Contains("Capture 2: South yard", await clipboard.TryGetTextAsync());
        Assert.True(source.IsEffectivelyEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "trace-filter-compact.png", shell.ContentRoot)));

        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        window.KeyTextInput("missing");
        await UiTestHost.WaitForAsync(() => hits.ItemsSource!.Cast<object>().Count() == 0);
        Assert.True(view.FindControl<TextBlock>("TraceFilterEmptyState")!.IsEffectivelyVisible);
        Assert.Null(runspace.SelectedTraceCapture);
        Assert.False(source.IsEffectivelyEnabled);
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => hits.ItemsSource!.Cast<object>().Count() == 4);
        Assert.Null(hits.SelectedItem);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedTraceCapture, north));

        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => hits.ContextMenu is { IsOpen: true });
        var oldCopy = Assert.Single(hits.ContextMenu!.Items.OfType<MenuItem>());
        await clipboard.SetTextAsync("unchanged");
        runspace.TraceFilter = "south";
        await UiTestHost.WaitForAsync(() => hits.ContextMenu is null && hits.SelectedItem is null);
        oldCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("unchanged", await clipboard.TryGetTextAsync());
        Assert.Null(runspace.SelectedTraceCapture);
        Assert.False(source.IsEffectivelyEnabled);

        TracepointHitEvent Capture(int hit, string message, string status) =>
            new(new TracepointHit(4, hit, path, 9, message, [new("status", "System.String", status, true)]), DateTimeOffset.UtcNow);
    }

    [AvaloniaFact]
    public async Task TraceGridsCopyExactCapturesAndRetireMenusWhenTheCaptureIsCleared()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1080;
        window.Height = 840;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var path = Path.Combine(shell.ContentRoot, "trace-source.ps1");
        var first = new TracepointValue("Payload", "System.String", "  data\nsecond line  ", true);
        var other = new TracepointValue("Empty", "System.String", "", true);
        runspace.RecordTracepointHit(new TracepointHitEvent(new TracepointHit(12, 7, path, 9,
            "Captured literal $Payload", [first, other]), DateTimeOffset.UtcNow));
        await ToggleTraceAsync(shell);
        var view = FindView(shell);
        var hits = view.FindControl<DataGrid>("TraceCaptureGrid")!;
        var values = view.FindControl<DataGrid>("TraceValuesGrid")!;
        await UiTestHost.WaitForAsync(() => IsFullyVisibleRow(hits, row => row is TracepointHitViewModel { Number: 1 }) &&
            IsFullyVisibleRow(values, value => ReferenceEquals(value, other)));
        var clipboard = window.Clipboard!;
        Assert.True(hits.Focus());
        Copy(window);
        var details = await clipboard.TryGetTextAsync();
        Assert.Contains("Captured literal $Payload", details);
        Assert.Contains("Breakpoint #12, native hit 7", details);
        Assert.Contains(path + ":9", details);
        Assert.Contains(first.DisplayValue, details);

        var valueRow = values.GetVisualDescendants().OfType<DataGridRow>().Single(row => ReferenceEquals(row.DataContext, first));
        var hit = runspace.SelectedTraceCapture;
        values.SelectedItem = first;
        Assert.True(values.Focus());
        Copy(window);
        Assert.Equal(first.DisplayValue, await clipboard.TryGetTextAsync());
        values.SelectedItem = other;
        Copy(window);
        Assert.Equal(string.Empty, await clipboard.TryGetTextAsync());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => values.ContextMenu is { IsOpen: true } opened &&
            opened.Items[0] is MenuItem { Bounds.Width: > 0 });
        var keyboardMenu = TopLevel.GetTopLevel(Assert.IsType<MenuItem>(values.ContextMenu!.Items[0]))!;
        keyboardMenu.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        keyboardMenu.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => values.ContextMenu is null);

        var point = valueRow.TranslatePoint(new Point(valueRow.Bounds.Width / 2, valueRow.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => values.ContextMenu is { IsOpen: true });
        var menu = values.ContextMenu!;
        var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Value Details"));
        await UiTestHost.WaitForAsync(() => action.Bounds.Width > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "trace-captured-value-menu.png", shell.ContentRoot)));
        var popup = TopLevel.GetTopLevel(action)!;
        var click = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(click, MouseButton.Left);
        popup.MouseUp(click, MouseButton.Left);
        Assert.Equal($"Variable: Payload\nType: System.String\nValue: {first.DisplayValue}", await clipboard.TryGetTextAsync());
        Assert.Same(hit, runspace.SelectedTraceCapture);
        Assert.Same(other, values.SelectedItem);
        await UiTestHost.WaitForAsync(() => values.ContextMenu is null);

        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => values.ContextMenu is { IsOpen: true });
        action = Assert.Single(values.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Value"));
        await clipboard.SetTextAsync("unmodified");
        runspace.ClearTraceCaptures();
        await UiTestHost.WaitForAsync(() => values.ContextMenu is null || !values.ContextMenu.IsOpen);
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("unmodified", await clipboard.TryGetTextAsync());

        static void Copy(Window target)
        {
            target.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            target.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        }
    }

    [AvaloniaFact]
    public async Task TraceLimitIsVisibleAndClosingTracePreservesTheHierarchy()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 700;
        shell.Window.Height = 560;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultExplorerMode = ResultExplorerMode.Hierarchical;
        var view = FindView(shell);
        runspace.RecordTracepointHit(new TracepointHitEvent(new TracepointHit(4, 1, string.Empty, 0,
            "Marker only", []), DateTimeOffset.UtcNow));
        runspace.ReportTracepointLimit(1000);
        await ToggleTraceAsync(shell);
        var notice = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!
            .FindControl<TextBlock>("TraceExplorerLimitNotice")!;
        await UiTestHost.WaitForAsync(() => notice.IsEffectivelyVisible &&
            notice.Text?.StartsWith("Capture limit reached", StringComparison.Ordinal) == true);
        var hits = view.FindControl<DataGrid>("TraceCaptureGrid")!;
        try
        {
            await UiTestHost.WaitForAsync(() => IsFullyVisibleRow(hits, row => row is TracepointHitViewModel { Number: 1 }));
        }
        catch (TimeoutException)
        {
            var presenter = hits.GetVisualDescendants().OfType<DataGridRowsPresenter>().SingleOrDefault();
            var rows = hits.GetVisualDescendants().OfType<DataGridRow>().Select(row => row.Bounds.ToString());
            var screenshot = await UiTestHost.CaptureAsync(shell.Window, "trace-limit-layout-failed.png", shell.ContentRoot);
            throw new InvalidOperationException(
                $"Trace hit clipped: view {view.Bounds}; grid {hits.Bounds}; rows viewport {presenter?.Bounds}; rows {string.Join(", ", rows)}. Screenshot: {screenshot}");
        }
        Assert.False(view.FindControl<Button>("TraceGoToSource")!.IsEffectivelyEnabled);
        Assert.False(view.FindControl<DataGrid>("TraceValuesGrid")!.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "trace-limit-layout-700.png", shell.ContentRoot)));
        await ToggleTraceAsync(shell);
        await UiTestHost.WaitForAsync(() => !notice.IsEffectivelyVisible && !view.IsEffectivelyVisible && runspace.ShowHierarchicalResults);
        Assert.Equal(ResultExplorerMode.Hierarchical, runspace.SelectedResultExplorerMode);
    }

    [AvaloniaFact]
    public async Task RendersLiveCapturesSeparatelyAndKeepsThemInTheOriginatingRunspace()
    {
        using var barrier = new PipelineTestBarrier();
        var folder = Directory.CreateTempSubdirectory("psa-trace-ui-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var first = Assert.Single(vm.Runspaces);
            var scriptPath = Path.Combine(folder.FullName, "streaming.ps1");
            await File.WriteAllTextAsync(scriptPath, $$"""
                $reading = 73
                $null = $reading
                {{barrier.WaitScript}}
                'pipeline-only'
                """, TestContext.Current.CancellationToken);
            await ConfigureTracepointAsync(shell, scriptPath, 2, "private capture", ["reading"]);

            first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await ToggleTraceAsync(shell);
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => barrier.IsReached && first.TraceCaptures.Count == 1 && first.IsBusy);
            var capture = Assert.Single(first.TraceCaptures);
            Assert.False(first.IsDebuggerStopped);
            Assert.Empty(first.ResultRows);
            Assert.Equal("73", Assert.Single(capture.Values).DisplayValue);
            first.TraceFilter = "READING 73";

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            Assert.NotSame(first, second);
            second.CommandText = "'second-only'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !second.IsBusy && second.ResultRows.Count == 1);
            Assert.Empty(second.TraceCaptures);
            Assert.False(second.IsTraceResultsMode);
            Assert.Empty(second.TraceFilter);
            second.TraceFilter = "unrelated";
            barrier.Release();
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.Count == 1);
            Assert.Same(capture, Assert.Single(first.TraceCaptures));
            Assert.Equal("pipeline-only", Assert.Single(first.ResultRows));
            Assert.DoesNotContain("private capture", first.ConsoleTranscript, StringComparison.Ordinal);

            vm.SelectedRunspace = first;
            await UiTestHost.WaitForAsync(() => FindView(shell).IsEffectivelyVisible &&
                ReferenceEquals(FindView(shell).FindControl<DataGrid>("TraceCaptureGrid")!.SelectedItem, capture));
            Assert.Same(capture, first.SelectedTraceCapture);
            Assert.Equal("READING 73", shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!
                .FindControl<TextBox>("TraceFilterInput")!.Text);
            first.CommandText = "'new execution'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.TraceCaptures.Count == 0);
            Assert.Null(first.SelectedTraceCapture);
            Assert.True(first.IsTraceResultsMode);
            Assert.Equal("READING 73", first.TraceFilter);
            Assert.Equal("new execution", Assert.Single(first.ResultRows));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SelectsCaptureAndRevealsSourceAtWideAndCompactWidths()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        var path = Path.Combine(scripts, "97-Tracepoints-Demo.ps1");
        await shell.ViewModel.OpenFolderAsync(scripts);
        var lines = await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken);
        var traceLine = Assert.Single(lines.Select((text, index) => (text, Line: index + 1)),
            candidate => candidate.text.Trim() == "[pscustomobject]@{").Line;
        await ConfigureTracepointAsync(shell, path, traceLine, "Station scan", ["station", "latencyMs", "state"], useDialog: true);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await shell.ViewModel.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TraceCaptures.Count == 3 && runspace.ResultRows.Count == 3);
        Assert.False(runspace.IsDebuggerStopped);

        var view = FindView(shell);
        await ToggleTraceAsync(shell);
        var captures = view.FindControl<DataGrid>("TraceCaptureGrid")!;
        var values = view.FindControl<DataGrid>("TraceValuesGrid")!;
        await UiTestHost.WaitForAsync(() => captures.IsEffectivelyVisible && captures.Bounds.Width > 0 &&
            captures.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
                row.DataContext is TracepointHitViewModel { Number: 3 } && row.Bounds.Height > 0));
        var third = captures.GetVisualDescendants().OfType<DataGridRow>()
            .Single(row => row.DataContext is TracepointHitViewModel { Number: 3 });
        var point = third.TranslatePoint(new Point(60, third.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(point, MouseButton.Left);
        shell.Window.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => runspace.SelectedTraceCapture?.Number == 3 &&
            values.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Degraded"));
        Assert.Equal("146", runspace.SelectedTraceCapture!.Values.Single(value => value.Name == "latencyMs").DisplayValue);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-trace-captures.png", shell.ContentRoot)));

        var source = view.FindControl<Button>("TraceGoToSource")!;
        var document = shell.ViewModel.SelectedDocument!;
        document.CaretLine = 2;
        ((IInvokeProvider)new ButtonAutomationPeer(source)).Invoke();
        await UiTestHost.WaitForAsync(() => document.CaretLine == traceLine);

        shell.Window.Width = 800;
        shell.Window.SetSidebarPaneWidth(640);
        shell.Window.SetInspectorPaneWidth(640);
        var layout = view.FindControl<Grid>("TraceCaptureLayout")!;
        var list = view.FindControl<Border>("TraceCaptureList")!;
        var details = view.FindControl<Border>("TraceCaptureDetails")!;
        await UiTestHost.WaitForAsync(() => layout.Bounds.Width <= 280 && Grid.GetRow(details) == 2 && details.Bounds.Height > 0);
        Assert.True(list.Bounds.Bottom <= details.Bounds.Top);
        Assert.InRange(values.Columns.Sum(column => column.ActualWidth), 195, values.Bounds.Width + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-trace-compact.png", shell.ContentRoot)));

        var splitter = view.FindControl<GridSplitter>("TraceCaptureSplitter")!;
        var hitsTab = view.FindControl<ToggleButton>("TraceShowHits")!;
        var valuesTab = view.FindControl<ToggleButton>("TraceShowValues")!;
        var compactSource = view.FindControl<Button>("TraceCompactGoToSource")!;
        Assert.True(splitter.Focus());
        for (var index = 0; index < 40; index++)
        {
            Press(shell.Window, Key.Up, PhysicalKey.ArrowUp);
        }
        await UiTestHost.WaitForAsync(() => list.Bounds.Height <= 100 &&
            IsFullyVisibleRow(captures, row => row is TracepointHitViewModel { Number: 3 }));
        Assert.InRange(list.Bounds.Height, 90, 100);
        Assert.True(IsFullyVisibleRow(values, row => row is TracepointValue));
        var preferredHeight = layout.RowDefinitions[0].Height;
        shell.Window.Width = 700;
        shell.Window.Height = 560;
        await UiTestHost.WaitForAsync(() => shell.Window.ClientSize == new Size(700, 560) &&
            hitsTab.IsFocused && !splitter.IsEffectivelyVisible && !details.IsEffectivelyVisible);
        Assert.True(hitsTab.IsChecked);
        Assert.False(valuesTab.IsChecked);
        await UiTestHost.WaitForAsync(() => IsFullyVisibleRow(captures, row => row is TracepointHitViewModel { Number: 3 }));
        Assert.True(captures.Focus());
        Press(shell.Window, Key.Up, PhysicalKey.ArrowUp);
        await UiTestHost.WaitForAsync(() => runspace.SelectedTraceCapture?.Number == 2);
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => runspace.SelectedTraceCapture?.Number == 3 &&
            IsFullyVisibleRow(captures, row => row is TracepointHitViewModel { Number: 3 }));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-trace-hits-minimum.png", shell.ContentRoot)));

        Assert.True(compactSource.Focus());
        shell.Window.Height = 960;
        await UiTestHost.WaitForAsync(() => source.IsFocused && details.IsEffectivelyVisible &&
            layout.RowDefinitions.Count == 3);
        Assert.Equal(preferredHeight, layout.RowDefinitions[0].Height);
        Assert.InRange(list.Bounds.Height, 90, 100);
        shell.Window.Height = 560;
        await UiTestHost.WaitForAsync(() => compactSource.IsFocused && hitsTab.IsChecked == true &&
            captures.IsEffectivelyVisible && !details.IsEffectivelyVisible);
        Assert.Equal(3, runspace.SelectedTraceCapture?.Number);

        Assert.True(hitsTab.Focus());
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.True(valuesTab.IsFocused);
        Press(shell.Window, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => valuesTab.IsChecked == true && values.IsEffectivelyVisible && !list.IsEffectivelyVisible);
        Assert.True(values.Focus());
        for (var index = 0; index < runspace.SelectedTraceCapture!.Values.Count &&
            values.SelectedItem is not TracepointValue { Name: "latencyMs" }; index++)
        {
            Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        }
        await UiTestHost.WaitForAsync(() => values.SelectedItem is TracepointValue { Name: "latencyMs", DisplayValue: "146" } &&
            IsFullyVisibleRow(values, row => row is TracepointValue { Name: "latencyMs" }));
        Assert.Same(runspace.TraceCaptures[2], runspace.SelectedTraceCapture);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-trace-values-minimum.png", shell.ContentRoot)));

        document.CaretLine = 2;
        Assert.True(compactSource.Focus());
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => document.CaretLine == traceLine);
        await ToggleTraceAsync(shell);
        await ToggleTraceAsync(shell);
        await UiTestHost.WaitForAsync(() => view.IsEffectivelyVisible && valuesTab.IsChecked == true &&
            ReferenceEquals(captures.SelectedItem, runspace.TraceCaptures[2]));
        shell.Window.SetSidebarPaneWidth(236);
        shell.Window.SetInspectorPaneWidth(240);
        shell.Window.Width = 1440;
        shell.Window.Height = 960;
        await UiTestHost.WaitForAsync(() => !valuesTab.IsEffectivelyVisible && captures.IsEffectivelyVisible &&
            values.IsEffectivelyVisible && Grid.GetColumn(details) == 2 && runspace.SelectedTraceCapture?.Number == 3);
        Assert.True(splitter.Focus());
        Press(shell.Window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => layout.ColumnDefinitions.Count == 3 &&
            layout.ColumnDefinitions[0].Width != new GridLength(6, GridUnitType.Star));
        var preferredWidth = layout.ColumnDefinitions[0].Width;
        shell.Window.Width = 700;
        shell.Window.Height = 560;
        await UiTestHost.WaitForAsync(() => valuesTab.IsFocused && valuesTab.IsChecked == true);
        shell.Window.Width = 1440;
        shell.Window.Height = 960;
        await UiTestHost.WaitForAsync(() => !valuesTab.IsEffectivelyVisible && layout.ColumnDefinitions.Count == 3 &&
            values.IsKeyboardFocusWithin);
        Assert.Equal(preferredWidth, layout.ColumnDefinitions[0].Width);

        var filter = view.FindAncestorOfType<RunspaceWorkspaceView>()!.FindControl<TextBox>("TraceFilterInput")!;
        Press(shell.Window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(filter.IsFocused);
        shell.Window.KeyTextInput("relay degraded");
        await UiTestHost.WaitForAsync(() => captures.ItemsSource!.Cast<object>().SequenceEqual([runspace.TraceCaptures[2]]) &&
            ReferenceEquals(captures.SelectedItem, runspace.TraceCaptures[2]) && values.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "trace-filter-station-scan.png", shell.ContentRoot)));

        await ToggleTraceAsync(shell);
        await UiTestHost.WaitForAsync(() => !view.IsEffectivelyVisible);
        Assert.Equal(3, runspace.ResultRows.Count);
        Assert.Equal(3, runspace.TraceCaptures.Count);
    }

    [AvaloniaFact]
    public async Task CompactTraceRemembersItsPanePerRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 560;
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        AddCapture(first, "first");
        await ToggleTraceAsync(shell);
        var view = FindView(shell);
        var hits = view.FindControl<ToggleButton>("TraceShowHits")!;
        var values = view.FindControl<ToggleButton>("TraceShowValues")!;
        await UiTestHost.WaitForAsync(() => values.IsEffectivelyVisible && values.Bounds.Width > 0);
        Assert.True(values.Focus());
        Press(window, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => values.IsChecked == true);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        second.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        AddCapture(second, "second");
        await ToggleTraceAsync(shell);
        await UiTestHost.WaitForAsync(() => hits.IsEffectivelyVisible && hits.IsChecked == true);
        Assert.Equal("second", second.SelectedTraceCapture!.Description);

        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => values.IsEffectivelyVisible && values.IsChecked == true);
        Assert.Equal("first", first.SelectedTraceCapture!.Description);

        static void AddCapture(RunspaceTabViewModel runspace, string text) =>
            runspace.RecordTracepointHit(new TracepointHitEvent(new TracepointHit(4, 1, string.Empty, 0,
                text, [new TracepointValue("reading", "System.String", text, true)]), DateTimeOffset.UtcNow));
    }

    private static bool IsFullyVisibleRow(DataGrid grid, Func<object?, bool> matches)
    {
        var presenter = grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().SingleOrDefault();
        return presenter is not null && grid.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
            matches(row.DataContext) && row is { IsEffectivelyVisible: true, Bounds.Height: > 0 } &&
            row.TranslatePoint(default, presenter) is { Y: var top } &&
            top >= -0.5 && top + row.Bounds.Height <= presenter.Bounds.Height + 0.5);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static TraceResultsView FindView(UiShellHandle shell) =>
        shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<TraceResultsView>("TraceResults")!;

    private static async Task ToggleTraceAsync(UiShellHandle shell)
    {
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var toggle = workspace.FindControl<ToggleButton>("TraceResultsToggle")!;
        await UiTestHost.WaitForAsync(() => toggle.IsEffectivelyVisible && toggle.Bounds.Width > 0);
        Assert.True(toggle.Focus());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        shell.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }

    private static async Task ConfigureTracepointAsync(
        UiShellHandle shell, string path, int line, string message, IReadOnlyList<string> variables, bool useDialog = false)
    {
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(path);
        vm.SelectedDocument!.CaretLine = line;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        var runspace = vm.SelectedRunspace!;
        var breakpoint = Assert.Single(runspace.Breakpoints);
        if (!useDialog)
        {
            Assert.Null(await vm.ApplyBreakpointTracepointAsync(runspace, breakpoint, new TracepointInfo(message, variables)));
        }
        else
        {
            shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            manager.FindControl<DataGrid>("BreakpointGrid")!.SelectedItem = breakpoint;
            var edit = manager.FindControl<Button>("EditTracepointButton")!;
            await UiTestHost.WaitForAsync(() => edit.IsEffectivelyEnabled);
            ((IInvokeProvider)new ButtonAutomationPeer(edit)).Invoke();
            var dialog = Assert.Single(manager.OwnedWindows.OfType<TracepointWindow>());
            dialog.FindControl<TextBox>("TracepointMessageInput")!.Text = message;
            dialog.FindControl<TextBox>("TracepointVariablesInput")!.Text = string.Join(", ", variables);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "debugger-tracepoint-setup.png", shell.ContentRoot)));
            ((IInvokeProvider)new ButtonAutomationPeer(dialog.FindControl<Button>("ApplyTracepointButton")!)).Invoke();
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && breakpoint.IsTracepoint);
            manager.Close();
        }
        Assert.Equal(new[] { line }, vm.SelectedDocument!.TracepointLines);
        Assert.False(vm.SelectedDocument.HasStoppingBreakpoints);
    }
}
