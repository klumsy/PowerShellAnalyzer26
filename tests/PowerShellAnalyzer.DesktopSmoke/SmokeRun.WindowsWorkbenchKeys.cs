using Avalonia;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.ReleaseVerification;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyWindowsWorkbenchKeysAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        Require(window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" }, "This replay needs a Win32 window.");
        var handle = window.TryGetPlatformHandle()!.Handle;
        var process = Environment.ProcessId;
        window.Width = 980;
        window.Height = 660;
        window.Activate();
        await WaitUntilAsync(() => window.IsActive && !runspace.IsStartingProfile && !runspace.IsBusy &&
            NativeWindowsKeyboard.TryActivate(handle, process));
        _report["Input"] = "Win32 SendInput scan codes; automation peers and focus calls for fixture setup";
        _report["RenderScaling"] = window.RenderScaling;

        await VerifyPipelineModuleAsync(window, owner, runspace, SendAsync);
        await VerifyProviderTreeKeyboardAsync(window, owner, runspace, SubmitAsync, SendAsync, "win32");
        await VerifyWindowsResultColumnJumpAsync(window, runspace, SubmitAsync, SendAsync);

        async Task SubmitAsync(string script, int expectedRows)
            => await SubmitWindowsFixtureAsync(window, runspace, script, expectedRows);

        Task SendAsync(Key key, KeyModifiers modifiers)
        {
            SendWindowsKey(window, key, modifiers);
            return Task.CompletedTask;
        }
    }

    private static async Task SubmitWindowsFixtureAsync(MainWindow window, RunspaceTabViewModel runspace, string script, int expectedRows)
    {
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        var revision = runspace.ExecutionRevision;
        Peer<IValueProvider>(input).SetValue(script);
        var run = FindById<Button>(window, "PsaConsoleRun");
        await WaitUntilAsync(() => run.IsEffectivelyEnabled);
        Invoke(run);
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.ExecutionRevision > revision &&
            runspace.ResultRows.Count == expectedRows);
    }

    private static void SendWindowsKey(Window target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var code = key switch
        {
            Key.Space => 0x39,
            Key.Back => 0x0e,
            Key.Tab => 0x0f,
            Key.F1 => 0x3b,
            Key.F3 => 0x3d,
            Key.F4 => 0x3e,
            Key.F5 => 0x3f,
            Key.F10 => 0x44,
            Key.F12 => 0x58,
            Key.S => 0x1f,
            Key.Enter => 0x1c,
            Key.Escape => 0x01,
            Key.PageDown => 0xe051,
            Key.Down => 0xe050,
            Key.Right => 0xe04d,
            Key.C => 0x2e,
            Key.F => 0x21,
            Key.G => 0x22,
            Key.P => 0x19,
            Key.R => 0x13,
            Key.End => 0xe04f,
            Key.Home => 0xe047,
            Key.OemMinus => 0x0c,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        ushort[] scanCodes = modifiers switch
        {
            KeyModifiers.None => [(ushort)code],
            KeyModifiers.Control => [0x1d, (ushort)code],
            KeyModifiers.Shift => [0x2a, (ushort)code],
            KeyModifiers.Control | KeyModifiers.Shift => [0x1d, 0x2a, (ushort)code],
            KeyModifiers.Alt => [0x38, (ushort)code],
            _ => throw new ArgumentOutOfRangeException(nameof(modifiers))
        };
        var handle = ForegroundWindowsHandle(target);
        Console.WriteLine($"Win32: {modifiers}+{key}");
        NativeWindowsKeyboard.Chord(handle, Environment.ProcessId, scanCodes, 1);
    }

    private static IntPtr ForegroundWindowsHandle(Window target) =>
        target.IsActive && target.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var handle } &&
            NativeWindowsKeyboard.IsForeground(handle, Environment.ProcessId)
            ? handle : throw new InvalidOperationException($"Windows focus left the test window '{target.Title}'.");

    private async Task VerifyWindowsResultColumnJumpAsync(MainWindow window, RunspaceTabViewModel runspace,
        Func<string, int, Task> submit, Func<Key, KeyModifiers, Task> send)
    {
        Stage("Jump to a distant Results column using Win32 keys");
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        const string script = """
            1..2 | ForEach-Object {
                $record = [ordered]@{ Station = "Station $_"; Zone = 'Coast' }
                foreach ($field in 1..12) { $record["Reading$field"] = $_ + $field }
                $record['CalibrationState'] = if ($_ -eq 1) { 'Ready' } else { 'Needs review' }
                [pscustomobject]$record
            }
            """;
        await submit(script, 2);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await WaitUntilAsync(() => runspace.ResultGroupingOptions.Contains("Zone") &&
            window.GetVisualDescendants().OfType<TreeDataGrid>().Any(grid => grid.Name == "ResultsTreeGrid" && grid.IsEffectivelyVisible));
        runspace.SetResultGroupingKeys(["Zone"]);
        await WaitUntilAsync(() => runspace.GroupedResultsTreeSource?.Items.FirstOrDefault()?.GroupKey == "Coast");
        var workspace = FindByName<RunspaceWorkspaceView>(window, "RunspaceWorkspace");
        var grid = FindByName<TreeDataGrid>(window, "ResultsTreeGrid");
        var source = runspace.GroupedResultsTreeSource!;
        await WaitUntilAsync(() => ReferenceEquals(grid.Source, source));
        source.Expand(new IndexPath(0));
        var path = new IndexPath(0, 1);
        source.RowSelection!.SelectedIndex = path;
        var model = source.RowSelection.SelectedItem!;
        var rowIndex = source.Rows.ModelIndexToRowIndex(path);
        await WaitUntilAsync(() => grid.TryGetCell(0, rowIndex) is { Bounds.Width: > 0 } &&
            ReferenceEquals(runspace.SelectedResultRow, model.Row) && window.ClientSize.Width == window.MinWidth);
        Require(grid.TryGetCell(0, rowIndex)!.Focus(), "Could not focus the original Results cell.");
        var inspector = runspace.CurrentInspectorRawValue;
        var history = runspace.ResultHistory;
        var revision = runspace.LatestExecutionRequestId;

        await send(Key.G, KeyModifiers.Control);
        var flyout = workspace.FindControl<Button>("ResultColumnChooserButton")!.Flyout!;
        var filter = workspace.FindControl<TextBox>("ResultColumnChooserFilter")!;
        var go = workspace.FindControl<Button>("ResultColumnChooserJump")!;
        var choices = workspace.FindControl<ListBox>("ResultColumnChooserList")!;
        await WaitUntilAsync(() => ReferenceEquals(window.FocusManager?.GetFocusedElement(), filter),
            () => $"The filter did not receive main-window focus: {window.FocusManager?.GetFocusedElement()}.");
        Peer<IValueProvider>(filter).SetValue("CalibrationState");
        await WaitUntilAsync(() => choices.ItemCount == 1 && choices.SelectedIndex == 0 && go.IsEffectivelyEnabled,
            () => $"The new filter did not select its only match: count {choices.ItemCount}, index {choices.SelectedIndex}.");
        await send(Key.Enter, KeyModifiers.None);
        var last = source.Columns.Count - 1;
        Require(Equals(source.Columns[last].Tag, "CalibrationState"), "The target column is not the farthest field.");
        await WaitUntilAsync(() => !flyout.IsOpen && grid.TryGetCell(last, rowIndex) is { IsFocused: true },
            () => $"The target did not gain focus: popup open {flyout.IsOpen}, target focused {grid.TryGetCell(last, rowIndex)?.IsFocused}, focus {window.FocusManager?.GetFocusedElement()}, status {((MainWindowViewModel)window.DataContext!).StatusText}.");
        var cell = grid.TryGetCell(last, rowIndex)!;
        var viewport = cell.FindAncestorOfType<ScrollContentPresenter>()!;
        var x = cell.TranslatePoint(default, viewport)!.Value.X;
        Require(x >= -1 && x + cell.Bounds.Width <= viewport.Bounds.Width + 1,
            $"The focused Results cell was clipped: {x:0.##} + {cell.Bounds.Width:0.##} in {viewport.Bounds.Width:0.##} DIP.");
        Require(ReferenceEquals(grid.Source, source) && ReferenceEquals(source.RowSelection.SelectedItem, model) &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, inspector) && ReferenceEquals(runspace.ResultHistory, history) &&
            runspace.LatestExecutionRequestId == revision, "Column navigation changed the selected object or execution.");

        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("No Results cell copied yet");
        await send(Key.C, KeyModifiers.Control | KeyModifiers.Shift);
        const string expected = "Needs review";
        Require(model.Row!["CalibrationState"] == expected, "The wrong station was selected.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await clipboard.TryGetTextAsync().WaitAsync(timeout.Token) != expected)
            await Task.Delay(30, timeout.Token);
        await CaptureAsync(window, "win32-results-column-jump.png");
        _report["ResultsColumnJump"] = new { Column = "CalibrationState", Copied = expected, ClientWidth = window.ClientSize.Width,
            EntireCellVisible = true, SameOutput = true, PopupEnter = "Win32" };
    }
}
