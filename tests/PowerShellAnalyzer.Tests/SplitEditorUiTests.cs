using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SplitEditorUiTests
{
    [AvaloniaFact]
    public async Task CompactSplitStatusKeepsBothCaretPositionsAndDiagnosticActionsVisible()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        window.Width = 1320;
        window.SetSidebarPaneWidth(180);
        vm.AutoParse = false;
        document.Text = string.Concat(Enumerable.Repeat("# Survey record\n", 44)) + "Write-Output @; Write-Output @";
        Assert.True(area.SetEditorSplit(true));
        await UiTestHost.WaitForAsync(() => Editors(window) is [var left, var right] && left.Text == document.Text && right.Text == document.Text);
        var panes = Editors(window);
        panes[0].CaretOffset = 0;
        panes[1].CaretOffset = document.Text.Length;
        var caretWidths = panes.Select(pane => Part<TextBlock>(pane, "EditorCaretStatus").Bounds.Width).ToArray();
        Assert.All(caretWidths, width => Assert.True(width > 0));

        window.Width = 940;
        await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Width - 940) < 1 && panes.All(pane => pane.Bounds.Width < 280));
        AssertStatusFits();

        await vm.ParseDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => document.ParseIssues.Count == 2 && panes.All(pane => Part<Button>(pane, "NextParseIssueButton").IsEffectivelyVisible));
        area.RestoreEditorLayout(true, 0.25);
        await UiTestHost.WaitForAsync(() => panes[0].Bounds.Width < 190);
        AssertStatusFits();
        Assert.False(Part<TextBlock>(panes[0], "EditorFileEncoding").IsEffectivelyVisible);
        Assert.True(Part<TextBlock>(panes[1], "EditorFileEncoding").IsEffectivelyVisible);
        foreach (var pane in panes)
        {
            var status = Part<Grid>(pane, "EditorStatusBar");
            var previous = Part<Button>(pane, "PreviousParseIssueButton");
            var next = Part<Button>(pane, "NextParseIssueButton");
            var toggle = Part<ToggleButton>(pane, "EditorProblemsToggle");
            Assert.True(toggle.Bounds.Width >= 18);
            Assert.InRange(RelativeTo(previous, status).Right, 1, RelativeTo(next, status).Left);
            Assert.InRange(RelativeTo(next, status).Right, 1, RelativeTo(Part<TextBlock>(pane, "EditorCaretStatus"), status).Left);
        }
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "split-editor-compact-status.png", shell.ContentRoot)));

        void AssertStatusFits()
        {
            for (var index = 0; index < panes.Length; index++)
            {
                var status = Part<Grid>(panes[index], "EditorStatusBar");
                var label = Part<TextBlock>(panes[index], "EditorCaretStatus");
                var caret = RelativeTo(label, status);
                Assert.True(caret.Width + 1 >= caretWidths[index]);
                Assert.InRange(caret.Right, 1, status.Bounds.Width + 0.5);
            }
        }

        static T Part<T>(TextEditor editor, string name) where T : Control =>
            editor.FindAncestorOfType<DocumentEditorView>()!.FindControl<T>(name)!;
        static Rect RelativeTo(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);
    }

    [AvaloniaFact]
    public async Task SwitchingTabsRestoresBothViewsWithoutReplacingTheOtherTabsPosition()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var original = Assert.Single(vm.Documents);
        original.Text = LongSource();
        var first = Assert.Single(Editors(window));
        first.TextArea.Focus();
        Press(window, Key.Oem5, PhysicalKey.Backslash, RawInputModifiers.Control | RawInputModifiers.Alt);
        var second = Assert.Single(Editors(window), editor => editor != first);
        await UiTestHost.WaitForAsync(() => second.TextArea.IsFocused);
        var firstRange = PutSelection(first, 22, backwards: true);
        var secondRange = PutSelection(second, 82, backwards: false);
        var firstOffset = await ScrollAwayAsync(first, 315, 24);
        var secondOffset = await ScrollAwayAsync(second, 1240, 46);
        Assert.NotEqual(firstOffset, secondOffset);

        vm.NewDocumentCommand.Execute(null);
        var other = vm.SelectedDocument!;
        other.Text = "$other = 3\n$other";
        await UiTestHost.WaitForAsync(() => Editors(window) is { Length: 2 } panes &&
            panes.All(editor => editor.Text == other.Text && editor.TextArea.TextView.ScrollOffset == default));
        Assert.All(Editors(window), editor => Assert.Equal(0, editor.SelectionLength));

        vm.SelectedDocument = original;
        await UiTestHost.WaitForAsync(() => Editors(window) is { Length: 2 } panes &&
            panes[0].TextArea.TextView.ScrollOffset == firstOffset && panes[1].TextArea.TextView.ScrollOffset == secondOffset);
        var restored = Editors(window);
        AssertSelection(restored[0], firstRange);
        AssertSelection(restored[1], secondRange);
        Assert.Same(restored[0].Document, restored[1].Document);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-tab-position-restored.png", shell.ContentRoot)));

        var wideWidth = window.Width;
        window.Width = window.MinWidth;
        await UiTestHost.WaitForAsync(() => Editors(window).Length == 1);
        window.Width = wideWidth;
        await UiTestHost.WaitForAsync(() => Editors(window) is { Length: 2 } panes &&
            panes[1].TextArea.TextView.ScrollOffset == secondOffset);
        AssertSelection(Editors(window)[1], secondRange);
    }

    [AvaloniaFact]
    public async Task SourceJumpAndRetiredTextDoNotRestoreAnOldSelectionOrViewport()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var original = Assert.Single(vm.Documents);
        original.Text = LongSource();
        var first = Assert.Single(Editors(window));
        PutSelection(first, 8, backwards: true);
        var saved = await ScrollAwayAsync(first, 980, 110);
        vm.NewDocumentCommand.Execute(null);
        var other = vm.SelectedDocument!;

        var destination = original.Text.LastIndexOf("$reading", StringComparison.Ordinal);
        vm.SelectedDocument = original;
        var editor = Assert.Single(Editors(window));
        editor.FindAncestorOfType<DocumentEditorView>()!.FocusSourceLocation(destination);
        await UiTestHost.WaitForAsync(() => editor.TextArea.TextView.VisualLinesValid &&
            editor.TextArea.TextView.VisualLines.LastOrDefault()?.LastDocumentLine.LineNumber == editor.Document.LineCount);
        Assert.Equal(destination, editor.CaretOffset);
        Assert.Equal(0, editor.SelectionLength);
        Assert.NotEqual(saved, editor.TextArea.TextView.ScrollOffset);

        PutSelection(editor, 22, backwards: true);
        await ScrollAwayAsync(editor, 390, 105);
        vm.SelectedDocument = other;
        original.Text = "# Changed while inactive\n$replacement = 12\n";
        vm.SelectedDocument = original;
        var fresh = Assert.Single(Editors(window));
        await UiTestHost.WaitForAsync(() => fresh.Text == original.Text && fresh.TextArea.TextView.ScrollOffset == default);
        Assert.Equal(0, fresh.SelectionLength);
    }

    [AvaloniaFact]
    public async Task SplitSharesExactTextAndUndoButRoutesCaretAndSelectionToTheFocusedPane()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var window = shell.Window;
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        var first = Assert.Single(Editors(window));
        const string source = "'left pane only'\n'right pane only'\n'never run this line'\n";
        first.Document.Text = source;
        first.CaretOffset = 2;
        Assert.True(first.TextArea.Focus());
        Press(window, Key.Oem5, PhysicalKey.Backslash, RawInputModifiers.Control | RawInputModifiers.Alt);
        var second = Assert.IsType<TextEditor>(Assert.Single(Editors(window), editor => editor != first));
        Assert.Same(first.Document, second.Document);
        await UiTestHost.WaitForAsync(() => second.TextArea.IsFocused);
        var rightStart = source.IndexOf("'right", StringComparison.Ordinal);
        second.CaretOffset = rightStart + 3;
        Assert.Equal(2, first.CaretOffset);
        Assert.Equal(second.CaretOffset, document.CaretOffset);

        var oldRevision = document.TextRevision;
        window.KeyTextInput("x");
        Assert.Equal(source.Insert(rightStart + 3, "x"), document.Text);
        Assert.Equal(oldRevision + 1, document.TextRevision);
        Assert.Equal(document.Text, first.Text);
        Assert.Equal(2, first.CaretOffset);
        Assert.True(first.TextArea.Focus());
        Assert.Equal(2, document.CaretOffset);
        Press(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.Equal(source, second.Text);
        Assert.Equal(source, document.Text);
        Press(window, Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
        Assert.Contains("'rixght pane only'", second.Text);
        first.Undo();

        const string selected = "'right pane only'";
        Assert.True(second.TextArea.Focus());
        second.Select(rightStart, selected.Length);
        await area.RunActiveSelectionAsync(vm);
        var runspace = Assert.Single(vm.Runspaces);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        Assert.Contains("right pane only", runspace.ResultRows);
        Assert.Equal(2, first.CaretOffset);

        second.CaretOffset = rightStart + 1;
        var splitButton = UiTestHost.FindRequiredDescendant<Button>(window, "DocumentSplitButton");
        splitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(first, Assert.Single(Editors(window)));
        Assert.Equal(rightStart + 1, first.CaretOffset);
        Assert.Equal(source, document.Text);
        first.Undo(); // An edit made before splitting is still in the document's own history.
        Assert.NotEqual(source, document.Text);
        first.Redo();
        Assert.Equal(source, document.Text);
    }

    [AvaloniaFact]
    public async Task SplitResizesAndStaysOnTheSelectedDraftWithoutMovingTheOtherViewport()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var original = Assert.Single(vm.Documents);
        var first = Assert.Single(Editors(window));
        original.Text = """
            #region @1 Build a telemetry sample
            function Get-BeaconReading {
                param([int] $SampleCount = 8)
                1..$SampleCount | ForEach-Object {
                    [pscustomobject]@{
                        Beacon = 'North Ridge'
                        Sample = $_
                        TemperatureC = 12.5 + $_ / 10
                    }
                }
            }
            $telemetry = @(Get-BeaconReading)
            $telemetry
            #endregion

            """ + new string('\n', 48) + """
            #region @2 Inspect a different part of the same draft
            $telemetry | Where-Object TemperatureC -gt 13 |
                Sort-Object TemperatureC -Descending |
                Select-Object Beacon, Sample, TemperatureC
            #endregion
            """;
        original.CaretOffset = 0;
        await UiTestHost.WaitForAsync(() => original.ParseSummary == "Parse succeeded.");
        Press(window, Key.Oem5, PhysicalKey.Backslash, RawInputModifiers.Meta | RawInputModifiers.Alt);
        var second = Assert.Single(Editors(window), editor => editor != first);
        await UiTestHost.WaitForAsync(() => second.TextArea.IsFocused);
        second.CaretOffset = original.Text.IndexOf("#region @2", StringComparison.Ordinal);
        var rightLine = second.TextArea.Caret.Line;
        second.ScrollToLine(rightLine);
        var rightStatus = second.FindAncestorOfType<DocumentEditorView>()!.FindControl<TextBlock>("EditorCaretStatus")!;
        await UiTestHost.WaitForAsync(() => second.TextArea.TextView.VerticalOffset > 0 && rightStatus.Text == $"Ln {rightLine}, Col 1");
        Assert.Equal(0, first.TextArea.TextView.VerticalOffset);
        await vm.RunRegion1Command.ExecuteAsync(null);
        var runspace = Assert.Single(vm.Runspaces);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 8);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => runspace.GroupedResultsTreeSource?.Rows.Count == 1);
        runspace.GroupedResultsTreeSource!.Expand(0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "split-editor-workbench.png", shell.ContentRoot)));

        var grip = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "EditorPaneSplitter");
        var previousWidth = first.Bounds.Width;
        Assert.True(grip.Focus());
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => first.Bounds.Width > previousWidth);
        Assert.True(second.TextArea.Focus());
        window.Width = window.MinWidth;
        await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Width - window.MinWidth) <= 1 && Editors(window) is { Length: 1 });
        Assert.Same(first, Assert.Single(Editors(window)));
        Assert.True(first.TextArea.IsFocused);
        Assert.Equal(rightLine, second.TextArea.Caret.Line);
        window.Width = 1440;
        await UiTestHost.WaitForAsync(() => Editors(window) is { Length: 2 });
        Assert.True(first.TextArea.IsFocused);
        Assert.Equal(rightLine, second.TextArea.Caret.Line);

        vm.NewDocumentCommand.Execute(null);
        var other = vm.SelectedDocument!;
        other.Text = "'only in the new untitled tab'";
        await UiTestHost.WaitForAsync(() => Editors(window) is { Length: 2 } panes && panes.All(editor => editor.Text == other.Text));
        vm.SelectedDocument = original;
        await UiTestHost.WaitForAsync(() => Editors(window) is { Length: 2 } panes && panes.All(editor => editor.Text == original.Text));
        Assert.NotEqual(original.Text, other.Text);
        window.FindControl<MenuItem>("SplitEditorMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Single(Editors(window));
    }

    [AvaloniaFact]
    public async Task DebugSelectionUsesTheSecondPaneAndStepsWithoutMovingTheFirstCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var first = Assert.Single(Editors(window));
        first.Text = "throw 'outside selection'\n$reading = 40\n$reading += 2\n$reading\n";
        first.CaretOffset = 4;
        Assert.True(first.TextArea.Focus());
        window.FindControl<MenuItem>("SplitEditorMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => Editors(window).Length == 2);
        var second = Assert.Single(Editors(window), editor => editor != first);
        await UiTestHost.WaitForAsync(() => second.TextArea.IsFocused);
        var start = second.Document.GetLineByNumber(2).Offset;
        second.Select(start, second.Document.TextLength - start);
        Press(window, Key.F11, PhysicalKey.F11, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 2);
        Assert.Equal(2, second.TextArea.Caret.Line);
        Assert.Equal(4, first.CaretOffset);
        Press(window, Key.F10, PhysicalKey.F10);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 3);
        Assert.Equal(3, second.TextArea.Caret.Line);
        Assert.Equal(4, first.CaretOffset);
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains(42));
        Assert.DoesNotContain("outside selection", runspace.ConsoleTranscript);
    }

    private static TextEditor[] Editors(Window window) => window.GetVisualDescendants().OfType<TextEditor>()
        .Where(editor => editor.Name == "Editor" && editor.IsEffectivelyVisible).ToArray();

    private static string LongSource() => string.Join('\n', Enumerable.Range(1, 145).Select(index => ((index % 7) switch
    {
        0 => "# Sample delivery with a fixed telemetry timestamp and a stable display name",
        1 => $"$reading = [pscustomobject]@{{ Location = 'North Ridge'; Sample = {index}; Millivolts = 918; Status = 'Nominal'; Source = 'Relay 42' }}",
        2 => "$reading | Select-Object Location, Sample, Millivolts, Status, Source",
        3 => "$reading | Where-Object Millivolts -gt 850 | Sort-Object Sample -Descending",
        _ => $"$reading.PSObject.Properties['Sample'].Value = {index}"
    }) + " # Verified cross-station delivery; keep the sample timestamp and relay name when inspecting this reading."));

    private static (int Anchor, int Active) PutSelection(TextEditor editor, int line, bool backwards)
    {
        var start = editor.Document.GetLineByNumber(line).Offset;
        var range = backwards ? (Anchor: start + 8, Active: start + 1) : (Anchor: start + 1, Active: start + 8);
        editor.CaretOffset = range.Active;
        editor.TextArea.Selection = Selection.Create(editor.TextArea, range.Anchor, range.Active);
        return range;
    }

    private static void AssertSelection(TextEditor editor, (int Anchor, int Active) expected)
    {
        Assert.Equal(expected.Active, editor.CaretOffset);
        var selection = editor.TextArea.Selection;
        Assert.Equal(expected.Anchor, editor.Document.GetOffset(selection.StartPosition.Location));
        Assert.Equal(expected.Active, editor.Document.GetOffset(selection.EndPosition.Location));
    }

    private static async Task<Vector> ScrollAwayAsync(TextEditor editor, double vertical, double horizontal)
    {
        var view = editor.TextArea.TextView;
        var scroll = (IScrollable)view;
        await UiTestHost.WaitForAsync(() => view.VisualLinesValid && scroll.Extent.Height - scroll.Viewport.Height >= vertical &&
            scroll.Extent.Width - scroll.Viewport.Width >= horizontal);
        scroll.Offset = new Vector(horizontal, vertical);
        await UiTestHost.WaitForAsync(() => view.VerticalOffset > 0 && view.HorizontalOffset > 0 && view.VisualLinesValid);
        return view.ScrollOffset;
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
