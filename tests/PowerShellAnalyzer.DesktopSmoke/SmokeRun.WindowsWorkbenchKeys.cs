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

        bool HasForeground() => window.IsActive && NativeWindowsKeyboard.IsForeground(handle, process);

        async Task SubmitAsync(string script, int expectedRows)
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

        Task SendAsync(Key key, KeyModifiers modifiers)
        {
            var code = key switch
            {
                Key.Space => 0x39,
                Key.Tab => 0x0f,
                Key.F5 => 0x3f,
                Key.F12 => 0x58,
                Key.S => 0x1f,
                Key.Enter => 0x1c,
                Key.PageDown => 0xe051,
                Key.C => 0x2e,
                Key.G => 0x22,
                Key.End => 0xe04f,
                Key.Home => 0xe047,
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            ushort[] scanCodes = modifiers switch
            {
                KeyModifiers.None => [(ushort)code],
                KeyModifiers.Control => [0x1d, (ushort)code],
                KeyModifiers.Control | KeyModifiers.Shift => [0x1d, 0x2a, (ushort)code],
                KeyModifiers.Alt => [0x38, (ushort)code],
                _ => throw new ArgumentOutOfRangeException(nameof(modifiers))
            };
            Require(HasForeground(),
                $"Windows focus left the test window before {modifiers}+{key}.");
            Console.WriteLine($"Win32: {modifiers}+{key}");
            NativeWindowsKeyboard.Chord(handle, process, scanCodes, 1);
            return Task.CompletedTask;
        }
    }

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
