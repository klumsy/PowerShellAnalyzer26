using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SplitEditorUiTests
{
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

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
