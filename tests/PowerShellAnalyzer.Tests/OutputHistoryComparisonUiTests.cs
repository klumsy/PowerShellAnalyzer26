using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class OutputHistoryComparisonUiTests
{
    [AvaloniaTheory]
    [InlineData(620)]
    [InlineData(880)]
    public async Task SearchRevealsTheExactOffscreenFieldAndTracksVisibleStates(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await Submit(vm, """
            1..80 | ForEach-Object {
                [pscustomobject]@{ StationId = ('Relay {0:000}' -f $_); Reading = $_; Outcome = 'Scheduled' }
            }
            [pscustomobject]@{ StationId = 'Retired'; Reading = 5; Outcome = 'Uninstalled' }
            """);
        await Submit(vm, """
            1..80 | ForEach-Object {
                [pscustomobject]@{ StationId = ('Relay {0:000}' -f $_); Reading = $_ + 1
                    Outcome = if ($_ -in 72, 76) { 'Validate antenna' } else { 'Verified' } }
            }
            """);
        var transcript = runspace.ConsoleTranscript;
        var execution = runspace.LatestExecutionRequestId;
        runspace.CommandText = "# Draft stays unchanged";
        shell.Window.FindControl<MenuItem>("OutputHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Assert.Single(shell.Window.OwnedWindows.OfType<OutputHistoryWindow>());
        Click(history, history.FindControl<Button>("OutputHistoryCompare")!);
        var dialog = Assert.Single(history.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
        dialog.Width = width;
        dialog.Height = dialog.MinHeight;
        var model = Assert.IsType<OutputHistoryComparisonViewModel>(dialog.DataContext);
        var rows = dialog.FindControl<DataGrid>("CompareRows")!;
        var fields = dialog.FindControl<DataGrid>("CompareFields")!;
        var pair = dialog.FindControl<ComboBox>("CompareMatchPicker")!;
        await UiTestHost.WaitForAsync(() => pair.IsEnabled && dialog.ClientSize.Width == width);
        pair.SelectedItem = model.MatchChoices.Single(item => item.PropertyName == "StationId");
        await UiTestHost.WaitForAsync(() => model.Rows.Count == 81 && model.Rows.Last().IsRemoved);
        Assert.True(rows.Focus());
        Press(dialog, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        var find = dialog.FindControl<TextBox>("CompareFindInput")!;
        var status = dialog.FindControl<TextBlock>("CompareFindStatus")!;
        await UiTestHost.WaitForAsync(() => find.IsFocused && find.Bounds.Width > 200);
        var first = model.Rows.Single(row => row.Identity.StartsWith("Relay 072", StringComparison.Ordinal));
        var other = model.Rows.Single(row => row.Identity.StartsWith("Relay 076", StringComparison.Ordinal));
        Assert.DoesNotContain(rows.GetVisualDescendants().OfType<DataGridRow>(), row => ReferenceEquals(row.DataContext, first));
        dialog.KeyTextInput("validate antenna");
        await UiTestHost.WaitForAsync(() => status.Text == "2 matches");
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => ExactField(first) && status.Text == "1 / 2" &&
            rows.GetVisualDescendants().OfType<DataGridRow>().Any(row => ReferenceEquals(row.DataContext, first) &&
                row.TranslatePoint(new Point(0, row.Bounds.Height / 2), rows) is { Y: > 0 } p && p.Y < rows.Bounds.Height));
        Assert.True(find.IsFocused);
        Press(dialog, Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => ExactField(other) && status.Text == "2 / 2");
        Press(dialog, Key.F3, PhysicalKey.F3);
        await UiTestHost.WaitForAsync(() => ExactField(first));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, $"output-history-find-{width}.png", shell.ContentRoot)));
        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => fields.IsKeyboardFocusWithin);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => dialog.OwnedWindows.Any(child => child.IsVisible));
        var detail = Assert.Single(dialog.OwnedWindows, child => child.IsVisible);
        Assert.Equal("Outcome", detail.FindControl<TextBox>("ComparedFieldPath")!.Text);
        Assert.Equal("Scheduled", detail.FindControl<TextBox>("ComparedFieldBaselineValue")!.Text);
        Assert.Equal("Validate antenna", detail.FindControl<TextBox>("ComparedFieldCurrentValue")!.Text);
        Press(detail, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !detail.IsVisible && fields.IsKeyboardFocusWithin);

        find.Text = "no such reading";
        Press(dialog, Key.F3, PhysicalKey.F3);
        Assert.True(ExactField(first));
        await UiTestHost.WaitForAsync(() => status.Text == "No matches");
        find.Text = "validate antenna";
        await UiTestHost.WaitForAsync(() => status.Text == "2 matches");

        var filter = dialog.FindControl<ComboBox>("CompareStateFilter")!;
        filter.SelectedItem = model.RowChoices.Single(choice => choice.Difference == CapturedOutputComparison.Status.Removed);
        await UiTestHost.WaitForAsync(() => status.Text == "No matches" && model.Rows.Count == 1);
        Assert.Equal("1 of 81 rows", model.RowFilterSummary);
        Assert.StartsWith("Retired", Assert.Single(model.Rows).Identity, StringComparison.Ordinal);
        find.Text = "uninstalled";
        await UiTestHost.WaitForAsync(() => status.Text == "1 match");
        Click(dialog, dialog.FindControl<Button>("CompareSwap")!);
        await UiTestHost.WaitForAsync(() => model.CanSearch && model.Rows.Count == 0 && status.Text == "No matches");
        Assert.False(dialog.FindControl<Button>("CompareFindNext")!.IsEnabled);
        Assert.Equal("No captured rows in this state.", model.EmptyMessage);
        filter.SelectedItem = model.RowChoices.Single(choice => choice.Difference == CapturedOutputComparison.Status.Added);
        await UiTestHost.WaitForAsync(() => status.Text == "1 match" && model.Rows.Count == 1);
        Press(dialog, Key.F3, PhysicalKey.F3);
        await UiTestHost.WaitForAsync(() => ExactField(Assert.Single(model.Rows)));
        Press(dialog, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !find.IsEffectivelyVisible && dialog.IsVisible && rows.IsKeyboardFocusWithin);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Equal("# Draft stays unchanged", runspace.CommandText);

        bool ExactField(CapturedOutputComparison.ComparedOutputRow row) => ReferenceEquals(model.SelectedRow, row) &&
            ReferenceEquals(fields.SelectedItem, row.Fields.Single(field => field.Name == "Outcome"));
    }

    [AvaloniaFact]
    public async Task SnapshotFindUsesTheVisibleNestedFieldsAndRetiresSearchOnClose()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        using var model = new OutputHistoryComparisonViewModel("Baseline.psa-results.json", Snapshot("Pending"),
            "Current.psa-results.json", Snapshot("Verified"));
        var dialog = new OutputHistoryComparisonWindow { DataContext = model };
        dialog.Show(shell.Window);
        await UiTestHost.WaitForAsync(() => model.CanSearch && model.SelectedFields.Count > 0);
        Press(dialog, Key.F, PhysicalKey.F, RawInputModifiers.Meta);
        var find = dialog.FindControl<TextBox>("CompareFindInput")!;
        var status = dialog.FindControl<TextBlock>("CompareFindStatus")!;
        await UiTestHost.WaitForAsync(() => find.IsFocused);
        find.Text = "Alder Ridge";
        await UiTestHost.WaitForAsync(() => status.Text == "No matches");
        Click(dialog, dialog.FindControl<CheckBox>("CompareShowSame")!);
        await UiTestHost.WaitForAsync(() => status.Text == "1 match");
        Click(dialog, dialog.FindControl<Button>("CompareFindNext")!);
        var fields = dialog.FindControl<DataGrid>("CompareFields")!;
        await UiTestHost.WaitForAsync(() => fields.SelectedItem is CapturedOutputComparison.ComparedOutputField
            { Name: "$.Survey.Label" });
        find.Text = "Survey.Stage";
        await UiTestHost.WaitForAsync(() => status.Text == "1 match");
        Press(dialog, Key.F3, PhysicalKey.F3);
        await UiTestHost.WaitForAsync(() => fields.SelectedItem is CapturedOutputComparison.ComparedOutputField
            { Name: "$.Survey.Stage", AfterText: "Verified" });
        find.Text = "pending worker search";
        dialog.Close();
        Assert.False(dialog.IsVisible);

        static ResultSnapshot Snapshot(string stage) => new(DateTimeOffset.UnixEpoch, 1,
        [new("Row", "PSCustomObject", "Row", ResultSnapshotKind.Record,
        [new("Survey", "PSCustomObject", "Survey", ResultSnapshotKind.Record,
        [new("Label", "System.String", "Alder Ridge", ResultSnapshotKind.Scalar, []),
            new("Stage", "System.String", stage, ResultSnapshotKind.Scalar, [])])])], false);
    }

    [AvaloniaFact]
    public async Task FieldDetailsCopiesExactMultilineCaptureWithoutTouchingTheWorkbench()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        const string baseline = "Harbor relay 07\nInspect the lower cabinet.\n";
        const string current = "Harbor relay 07\nInspect the upper cabinet.  \n";
        await Submit(vm, "[pscustomobject]@{ Id = 7; Notes = \"Harbor relay 07`nInspect the lower cabinet.`n\" }");
        await Submit(vm, "[pscustomobject]@{ Id = 7; Notes = \"Harbor relay 07`nInspect the upper cabinet.  `n\"; Operator = 'Ridge crew' }");
        runspace.CommandText = "# Unsubmitted draft";
        var execution = runspace.LatestExecutionRequestId;
        shell.Window.FindControl<MenuItem>("OutputHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Assert.Single(shell.Window.OwnedWindows.OfType<OutputHistoryWindow>());
        Click(history, history.FindControl<Button>("OutputHistoryCompare")!);
        var comparison = Assert.Single(history.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
        var model = Assert.IsType<OutputHistoryComparisonViewModel>(comparison.DataContext);
        await UiTestHost.WaitForAsync(() => model.SelectedFields.Any(field => field.Name == "Notes"));
        var grid = comparison.FindControl<DataGrid>("CompareFields")!;
        var button = comparison.FindControl<Button>("CompareViewFieldValues");
        Assert.NotNull(button);
        Assert.False(button.IsEnabled);
        var note = Assert.Single(model.SelectedFields, field => field.Name == "Notes");
        grid.SelectedItem = note;
        await UiTestHost.WaitForAsync(() => button.IsEnabled);
        Assert.True(grid.Focus());
        Press(comparison, Key.Enter, PhysicalKey.Enter);
        var details = await GetDetailsAsync();
        Assert.Equal("Notes", details.FindControl<TextBox>("ComparedFieldPath")!.Text);
        var before = details.FindControl<TextBox>("ComparedFieldBaselineValue")!;
        var after = details.FindControl<TextBox>("ComparedFieldCurrentValue")!;
        Assert.True(before.IsReadOnly && after.IsReadOnly);
        Assert.Equal(baseline, before.Text);
        Assert.Equal(current, after.Text);
        var width = details.MinWidth;
        details.Width = width;
        await UiTestHost.WaitForAsync(() => details.ClientSize.Width == width && before.Bounds.Width > 190 && after.Bounds.Width > 190);
        await UiTestHost.CaptureAsync(details, "output-history-field-values.png", shell.ContentRoot);
        await ExpectCopyAsync(details, "ComparedFieldCopyBaseline", baseline);
        await ExpectCopyAsync(details, "ComparedFieldCopyCurrent", current);
        await ExpectCopyAsync(details, "ComparedFieldCopyPath", "Notes");
        Press(details, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !details.IsVisible && grid.IsKeyboardFocusWithin);
        Assert.Same(note, grid.SelectedItem);

        grid.SelectedItem = Assert.Single(model.SelectedFields, field => field.Name == "Operator");
        Click(comparison, button);
        var oneSided = await GetDetailsAsync();
        Assert.Equal("(not present)", oneSided.FindControl<TextBox>("ComparedFieldBaselineValue")!.Text);
        Assert.False(oneSided.FindControl<Button>("ComparedFieldCopyBaseline")!.IsEnabled);
        await ExpectCopyAsync(oneSided, "ComparedFieldCopyCurrent", "Ridge crew");
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal("# Unsubmitted draft", runspace.CommandText);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !history.IsVisible && !comparison.IsVisible && !oneSided.IsVisible);

        async Task<Window> GetDetailsAsync()
        {
            await UiTestHost.WaitForAsync(() => comparison.OwnedWindows.Any(child => child.IsVisible &&
                child.FindControl<TextBox>("ComparedFieldCurrentValue") is { Bounds.Width: > 0 }));
            return Assert.Single(comparison.OwnedWindows, child => child.IsVisible);
        }

        static async Task ExpectCopyAsync(Window detail, string button, string expected)
        {
            var clipboard = detail.Clipboard!;
            await clipboard.SetTextAsync("Previous clipboard");
            var status = button switch
            {
                "ComparedFieldCopyBaseline" => "Copied baseline value.",
                "ComparedFieldCopyCurrent" => "Copied current value.",
                _ => "Copied field path."
            };
            Click(detail, detail.FindControl<Button>(button)!);
            await UiTestHost.WaitForAsync(() => detail.FindControl<TextBlock>("ComparedFieldNotice")!.Text == status);
            Assert.Equal(expected, await clipboard.TryGetTextAsync());
        }
    }

    [AvaloniaFact]
    public async Task CompareNativeOutputByKeyAcrossReorderingWithoutReplacingLiveResults()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        await Submit(vm, """
            [pscustomobject]@{ Id = 'Ridge'; Reading = 42; State = 'Ready' }
            [pscustomobject]@{ Id = 'Harbor'; Reading = 18; State = 'Ready' }
            [pscustomobject]@{ Id = 'Dunes'; Reading = 7; State = 'Standby' }
            """);
        await Submit(vm, """
            [pscustomobject]@{ Id = 'Harbor'; Reading = 18; State = 'Ready' }
            [pscustomobject]@{ Id = 'Ridge'; Reading = 46; State = 'Ready' }
            [pscustomobject]@{ Id = 'Orchard'; Reading = 24; State = 'New' }
            """);
        var originalRows = first.ResultRows.ToArray();
        var originalTree = first.GroupedResultsTreeSource;
        var originalTranscript = first.ConsoleTranscript;
        first.CommandText = "unfinished pipeline";
        var originalExecution = first.LatestExecutionRequestId;
        var window = shell.Window;
        window.FindControl<MenuItem>("OutputHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var history = Assert.Single(window.OwnedWindows.OfType<OutputHistoryWindow>());
        var compareButton = history.FindControl<Button>("OutputHistoryCompare")!;
        Click(history, compareButton);
        var dialog = Assert.Single(history.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
        var view = Assert.IsType<OutputHistoryComparisonViewModel>(dialog.DataContext);
        var picker = dialog.FindControl<ComboBox>("CompareMatchPicker")!;
        await UiTestHost.WaitForAsync(() => picker.IsEnabled && view.Rows.Count == 3);
        Assert.Equal(1, view.Baseline!.Run!.Number);
        Assert.Equal(2, view.Current!.Run!.Number);
        Assert.All(view.Rows, row => Assert.True(row.IsChanged));

        picker.SelectedItem = Assert.Single(view.MatchChoices, item => item.PropertyName == "Id");
        await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.IsAdded));
        var ridge = Assert.Single(view.Rows, row => row.IsChanged);
        Assert.Equal(("Ridge  [String]", "#1", "#2"), (ridge.Identity, ridge.BeforeRow, ridge.AfterRow));
        Assert.Equal(("42", "46"), ridge.Fields.Where(field => field.Name == "Reading")
            .Select(field => (field.BeforeText, field.AfterText)).Single());
        Assert.Equal("Orchard  [String]", Assert.Single(view.Rows, row => row.IsAdded).Identity);
        Assert.Equal("Dunes  [String]", Assert.Single(view.Rows, row => row.IsRemoved).Identity);
        Assert.DoesNotContain(view.Rows, row => row.Identity == "Harbor  [String]");
        Click(dialog, dialog.FindControl<CheckBox>("CompareShowSame")!);
        await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.Difference == CapturedOutputComparison.Status.SameCaptured));
        Assert.Equal("Harbor  [String]", Assert.Single(view.Rows, row => row.State == "Same captured").Identity);
        var grid = dialog.FindControl<DataGrid>("CompareRows")!;
        grid.SelectedItem = ridge;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(view.SelectedRow, ridge) && dialog.FindControl<DataGrid>("CompareFields")!.IsReadOnly);
        dialog.Width = dialog.MinWidth;
        await UiTestHost.WaitForAsync(() => dialog.ClientSize.Width == dialog.MinWidth);
        await UiTestHost.CaptureAsync(dialog, "output-history-keyed-comparison.png", shell.ContentRoot);
        var currentButton = dialog.FindControl<Button>("CompareInspectCurrent")!;
        var baselineButton = dialog.FindControl<Button>("CompareInspectBaseline")!;
        await UiTestHost.WaitForAsync(() => baselineButton.IsEnabled && currentButton.IsEnabled);
        Assert.True(grid.Focus());
        Press(dialog, Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        await VerifyCapturedRowAsync(2, 2, "46", grid);
        Click(dialog, baselineButton);
        await VerifyCapturedRowAsync(1, 1, "42", baselineButton);
        Click(dialog, dialog.FindControl<Button>("CompareSwap")!);
        await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.IsRemoved && row.Identity == "Orchard  [String]"));
        Assert.Equal((2L, 1L), (view.Baseline!.Run!.Number, view.Current!.Run!.Number));
        Assert.Equal("Dunes  [String]", Assert.Single(view.Rows, row => row.IsAdded).Identity);
        grid.SelectedItem = Assert.Single(view.Rows, row => row.IsRemoved);
        await UiTestHost.WaitForAsync(() => baselineButton.IsEnabled && !currentButton.IsEnabled);
        Assert.True(grid.Focus());
        Press(dialog, Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Assert.Empty(dialog.OwnedWindows);
        grid.SelectedItem = Assert.Single(view.Rows, row => row.IsChanged);
        Click(dialog, baselineButton);
        await VerifyCapturedRowAsync(2, 2, "46", baselineButton);

        Assert.Equal(originalRows, first.ResultRows.ToArray());
        Assert.Same(originalTree, first.GroupedResultsTreeSource);
        Assert.Equal(originalTranscript, first.ConsoleTranscript);
        Assert.Equal(originalExecution, first.LatestExecutionRequestId);
        Assert.Equal("unfinished pipeline", first.CommandText);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && history.IsVisible);

        Click(history, compareButton);
        var reopened = Assert.Single(history.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !history.IsVisible && !reopened.IsVisible);
        Assert.NotSame(first, vm.SelectedRunspace);

        async Task VerifyCapturedRowAsync(long runNumber, int rowNumber, string reading, Control focus)
        {
            await UiTestHost.WaitForAsync(() => dialog.OwnedWindows.OfType<OutputHistoryWindow>().Any());
            var capture = Assert.Single(dialog.OwnedWindows.OfType<OutputHistoryWindow>());
            var captured = Assert.IsType<OutputHistoryViewModel>(capture.DataContext);
            var objects = capture.FindControl<DataGrid>("RecordedObjects")!;
            await UiTestHost.WaitForAsync(() => objects.IsKeyboardFocusWithin && objects.SelectedItem is CapturedPipelineObject);
            Assert.Equal(runNumber, Assert.Single(captured.Runs).Number);
            Assert.Equal(rowNumber, Assert.IsType<CapturedPipelineObject>(objects.SelectedItem).Number);
            Assert.Contains(captured.SelectedObject!.ComparableShape!.Fields, field => field.Name == "Reading" && field.Scalar?.Text == reading);
            Assert.False(capture.FindControl<Button>("OutputHistoryCompare")!.IsVisible);
            Press(capture, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !capture.IsVisible && focus.IsKeyboardFocusWithin);
        }
    }

    private static async Task Submit(MainWindowViewModel vm, string command)
    {
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = command;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CommandText.Length == 0 &&
            runspace.TranscriptBlocks.LastOrDefault(block => block.HasCommandText) is { HasCompletionPrompt: true } &&
            runspace.ConsoleTranscript.TrimEnd().EndsWith(runspace.CurrentPromptText.TrimEnd(), StringComparison.Ordinal));
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, physical, null);

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
