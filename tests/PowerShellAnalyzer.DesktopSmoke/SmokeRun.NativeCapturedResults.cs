using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeCapturedResultsAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace,
        Func<string, int, Task> submit, string backend, Func<Window, Task> waitForInput, Func<Window, Key, KeyModifiers, Task> send)
    {
        Stage("Follow captured Results rows and fields with native keys");
        await submit("""
            [pscustomobject]@{ StationId = 'Beacon'; Survey = [ordered]@{ Readings = @(18, 24); State = 'Ready' } }
            [pscustomobject]@{ StationId = 'Harbor'; Survey = [ordered]@{ Readings = @(7); State = 'Ready' } }
            """, 2);
        var baseline = await owner.CaptureLiveResultsForComparisonAsync(CancellationToken.None);
        await submit("""
            [pscustomobject]@{ StationId = 'Harbor'; Survey = [ordered]@{ State = 'Ready'; Readings = @(7) } }
            [pscustomobject]@{ StationId = 'Beacon'; Survey = [ordered]@{ State = 'Ready'; Readings = @(18, 31) } }
            """, 2);
        var current = await owner.CaptureLiveResultsForComparisonAsync(CancellationToken.None);
        Require(baseline is not null && current is not null, "Both native comparison fixtures must be captured.");

        await submit("'Live results are independent'", 1);
        var revision = runspace.LatestExecutionRequestId;
        var liveOutput = runspace.ResultRows.Single();
        var history = runspace.ResultHistory;
        const string draft = "# keep the current REPL draft";
        runspace.CommandText = draft;

        OutputHistoryComparisonWindow.ShowLiveComparison(window, "Stations baseline.psa-results.json", baseline!.Snapshot, current!);
        var comparison = await GetDialogAsync<OutputHistoryComparisonWindow>(window);
        comparison.Width = comparison.MinWidth;
        comparison.Height = comparison.MinHeight;
        var model = (OutputHistoryComparisonViewModel)comparison.DataContext!;
        await WaitUntilAsync(() => model.CanChooseMatch);
        model.Match = model.MatchChoices.Single(choice => choice.PropertyName == "StationId");
        await WaitUntilAsync(() => model.CanSearch && model.SelectedRow is { Identity: "Beacon  [String]", BeforeNumber: 1, AfterNumber: 2 });
        var rows = FindByName<DataGrid>(comparison, "CompareRows");
        var fields = FindByName<DataGrid>(comparison, "CompareFields");
        await waitForInput(comparison);
        Require(rows.Focus(), "Could not focus the compared rows.");
        await send(comparison, Key.Right, KeyModifiers.Alt);
        var rowCapture = await GetDialogAsync<ResultsSnapshotWindow>(comparison);
        var rowGrid = FindByName<TreeDataGrid>(rowCapture, "SnapshotGrid");
        await waitForInput(rowCapture);
        await WaitUntilAsync(() => rowGrid.IsKeyboardFocusWithin);
        Require(rowGrid.RowSelection?.SelectedIndex == new IndexPath(1) &&
            rowGrid.RowSelection?.SelectedItem is ResultSnapshotNode root &&
            root.Children.Any(node => node.Name == "StationId" && node.Text == "Beacon"), "Comparison opened the wrong captured row.");
        await send(rowCapture, Key.Escape, KeyModifiers.None);
        await WaitUntilAsync(() => !rowCapture.IsVisible && rows.IsKeyboardFocusWithin);
        await waitForInput(comparison);

        await send(comparison, Key.Enter, KeyModifiers.None);
        await WaitUntilAsync(() => fields.IsKeyboardFocusWithin && fields.SelectedItem is CapturedOutputComparison.ComparedOutputField);
        await send(comparison, Key.Enter, KeyModifiers.None);
        var values = await GetDialogAsync<ComparedFieldValuesWindow>(comparison);
        await waitForInput(values);
        Require(FindByName<TextBox>(values, "ComparedFieldPath").Text == "$.Survey[\"Readings\"][1]" &&
            FindByName<TextBox>(values, "ComparedFieldBaselineValue").Text == "24" &&
            FindByName<TextBox>(values, "ComparedFieldCurrentValue").Text == "31", "Field values did not follow the selected row.");
        await RevealAsync("ComparedFieldRevealBaseline", new IndexPath(0, 1, 0, 1), "24");
        await RevealAsync("ComparedFieldRevealCurrent", new IndexPath(1, 1, 1, 1), "31");
        await send(values, Key.Escape, KeyModifiers.None);
        await WaitUntilAsync(() => !values.IsVisible && fields.IsKeyboardFocusWithin);
        await waitForInput(comparison);
        await send(comparison, Key.Escape, KeyModifiers.None);
        await WaitUntilAsync(() => !comparison.IsVisible);
        await waitForInput(window);
        Require(runspace.LatestExecutionRequestId == revision && ReferenceEquals(runspace.ResultHistory, history) &&
            ReferenceEquals(runspace.ResultRows.Single(), liveOutput) && runspace.CommandText == draft,
            "Comparison navigation changed the live output, execution, or draft.");
        _report["NativeCapturedResults"] = new { Key = "Beacon", BaselineValue = 24, CurrentValue = 31,
            ReorderedRowsAndKeys = true, KeyboardReturn = true, LiveResultsAndDraftUnchanged = true };

        async Task RevealAsync(string buttonName, IndexPath expected, string value)
        {
            var button = FindByName<Button>(values, buttonName);
            Require(button.Focus(), "Could not focus a field Reveal action.");
            await send(values, Key.Enter, KeyModifiers.None);
            var capture = await GetDialogAsync<ResultsSnapshotWindow>(values);
            var grid = FindByName<TreeDataGrid>(capture, "SnapshotGrid");
            await waitForInput(capture);
            await WaitUntilAsync(() => grid.IsKeyboardFocusWithin);
            Require(grid.RowSelection?.SelectedIndex == expected && FindByName<TextBox>(capture, "SnapshotValue").Text == value,
                "Field Reveal did not select the exact saved child slot.");
            if (value == "31") await CaptureAsync(capture, $"{backend}-captured-comparison-field.png");
            await send(capture, Key.Escape, KeyModifiers.None);
            await WaitUntilAsync(() => !capture.IsVisible && button.IsFocused);
            await waitForInput(values);
        }
    }
}
