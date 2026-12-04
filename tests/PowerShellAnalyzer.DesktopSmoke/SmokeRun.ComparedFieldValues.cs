using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyComparedFieldValuesAsync(MainWindow window, RunspaceTabViewModel runspace, Func<string, int, Task> submit)
    {
        Stage("Review and copy a compared multiline value in an owned native window");
        const string baseline = "Relay North\r\nMeasured at the east feeder.\r\n";
        const string current = "Relay North\r\nMoved to the west feeder.  \r\n";
        await submit("[pscustomobject]@{ Station = 'Relay North'; Notes = \"Relay North`r`nMeasured at the east feeder.`r`n\" }", 1);
        var beforeRun = runspace.CaptureOutputHistory()[0].Number;
        await submit("[pscustomobject]@{ Station = 'Relay North'; Notes = \"Relay North`r`nMoved to the west feeder.  `r`n\" }", 1);
        var afterRun = runspace.CaptureOutputHistory()[0].Number;
        var liveRow = runspace.ResultRows.Single();
        var execution = runspace.LatestExecutionRequestId;
        runspace.CommandText = "# Preserve the unsubmitted command";

        var historyTask = window.ShowOutputHistoryAsync();
        var history = await GetDialogAsync<OutputHistoryWindow>(window);
        var compare = FindByName<Button>(history, "OutputHistoryCompare");
        await WaitUntilAsync(() => compare.IsEffectivelyEnabled && compare.Bounds.Width > 0);
        Invoke(compare);
        var comparison = await GetDialogAsync<OutputHistoryComparisonWindow>(history);
        var view = (OutputHistoryComparisonViewModel)comparison.DataContext!;
        view.Current = view.Runs.Single(choice => choice.Run?.Number == afterRun);
        view.Baseline = view.Runs.Single(choice => choice.Run?.Number == beforeRun);
        await WaitUntilAsync(() => view.SelectedFields.Any(field => field.Name == "Notes"));
        var fields = FindByName<DataGrid>(comparison, "CompareFields");
        var field = view.SelectedFields.Single(entry => entry.Name == "Notes");
        fields.SelectedItem = field;
        await WaitUntilAsync(() => FindByName<Button>(comparison, "CompareViewFieldValues").IsEnabled && fields.Bounds.Height > 0);
        Require(fields.Focus(), "The native field grid could not take focus.");
        Press(fields, Key.Enter, PhysicalKey.Enter);
        var values = await GetDialogAsync<ComparedFieldValuesWindow>(comparison);
        var before = FindByName<TextBox>(values, "ComparedFieldBaselineValue");
        var after = FindByName<TextBox>(values, "ComparedFieldCurrentValue");
        var copy = FindByName<Button>(values, "ComparedFieldCopyCurrent");
        values.Width = values.MinWidth;
        await WaitUntilAsync(() => Math.Abs(values.ClientSize.Width - values.MinWidth) < 1.5 &&
            before.Bounds.Width > 190 && after.Bounds.Width > 190 && copy.Bounds.Height > 0);
        Require(field.BeforeText == baseline && field.AfterText == current && before.IsReadOnly && after.IsReadOnly,
            "The compared capture lost its line endings or the viewer allowed edits.");
        var clipboard = values.Clipboard ?? throw new InvalidOperationException("Native clipboard unavailable.");
        Invoke(copy);
        await WaitUntilAsync(() => FindByName<TextBlock>(values, "ComparedFieldNotice").Text == "Copied current value.");
        Require(await clipboard.TryGetTextAsync().WaitAsync(TimeSpan.FromSeconds(5)) == current,
            "The native clipboard lost whitespace or copied another field.");
        await CaptureAsync(values, "native-compared-field-values.png");
        Press(after, Key.Escape, PhysicalKey.Escape);
        await WaitUntilAsync(() => !values.IsVisible && fields.IsKeyboardFocusWithin);
        Require(ReferenceEquals(field, fields.SelectedItem) && ReferenceEquals(liveRow, runspace.ResultRows.Single()) &&
            execution == runspace.LatestExecutionRequestId && runspace.CommandText == "# Preserve the unsubmitted command",
            "Reviewing the field changed the selection, live output, execution, or draft.");
        Press(fields, Key.Escape, PhysicalKey.Escape);
        await WaitUntilAsync(() => !comparison.IsVisible);
        history.Close();
        await historyTask;
        _report["ComparedFieldValues"] = new { BaselineRun = beforeRun, CurrentRun = afterRun, Path = field.Name,
            CopyPreservedCrLfAndSpaces = true, FieldFocusRestored = true, LiveOutputUnchanged = true };
    }
}
