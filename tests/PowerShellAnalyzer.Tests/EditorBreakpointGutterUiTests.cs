using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorBreakpointGutterUiTests
{
    [AvaloniaFact]
    public async Task PausedAndFoldedMarkersDescribeTheirExactSourceLinesWithinTheSameLane()
    {
        var root = Directory.CreateTempSubdirectory("psa-gutter-markers-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(root.FullName, "station.ps1");
            await File.WriteAllTextAsync(path, "#region Station\n$station = 'North'\nWrite-Output $station\nWrite-Output 'checked'\n#endregion\n'complete'\n" +
                string.Concat(Enumerable.Repeat("# Scroll padding\n", 40)), token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var vm = shell.ViewModel;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            var runspace = vm.SelectedRunspace!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            var status = UiTestHost.FindRequiredDescendant<TextBlock>(window, "EditorCaretStatus");
            var view = editor.TextArea.TextView;
            var gutter = Assert.Single(editor.TextArea.LeftMargins.OfType<AbstractMargin>(), item => item.Name == "EditorMarkerGutter");
            var folding = Assert.Single(editor.TextArea.LeftMargins.OfType<FoldingMargin>()).FoldingManager;
            await UiTestHost.WaitForAsync(() => folding.AllFoldings.Any() && view.VisualLinesValid && view.GetVisualLine(3) is not null);
            await vm.ToggleBreakpointCommand.ExecuteAsync(3);
            await vm.ToggleBreakpointCommand.ExecuteAsync(4);
            var tracepoint = Assert.Single(runspace.Breakpoints, point => point.Line == 4);
            Assert.Null(await vm.ApplyBreakpointTracepointAsync(runspace, tracepoint, new TracepointInfo("checked", [])));
            document.BookmarkLines.Add(3);
            document.BookmarkLines.Add(4);
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 3);

            // Keep the executing file valid while exercising a diagnostic on the paused line.
            var offset = editor.Document.GetLineByNumber(3).Offset;
            document.SetParseFeedback("1 parse issue", [new(new ParseIssue("Example warning", 3, 1, "Write-Output", offset, offset + 12))]);
            await UiTestHost.WaitForAsync(() => view.VisualLinesValid && view.GetVisualLine(3) is not null);
            Assert.Equal(14, gutter.Bounds.Width);
            var footer = UiTestHost.FindRequiredDescendant<Grid>(window, "EditorStatusBar");
            var nextIssue = UiTestHost.FindRequiredDescendant<Button>(window, "NextParseIssueButton");
            Assert.Equal("Ln 3, Col 1", status.Text);
            Assert.InRange(nextIssue.TranslatePoint(new Point(nextIssue.Bounds.Width, 0), footer)!.Value.X,
                0, status.TranslatePoint(default, footer)!.Value.X);
            Assert.InRange(status.TranslatePoint(new Point(status.Bounds.Width, 0), footer)!.Value.X, 0, footer.Bounds.Width);
            var pausedAt = Location(3, 7);
            window.MouseMove(pausedAt);
            const string expanded = "Paused at line 3; breakpoint at line 3; bookmark at line 3; diagnostic at line 3";
            await UiTestHost.WaitForAsync(() => ToolTip.GetTip(gutter) is TextBlock tip && tip.Text == expanded);
            Assert.Equal(expanded, AutomationProperties.GetHelpText(gutter));
            Assert.Equal(expanded, AutomationProperties.GetHelpText(status));
            await UiTestHost.WaitForAsync(() => ToolTip.GetIsOpen(gutter));
            window.MouseMove(Location(4, 7));
            await UiTestHost.WaitForAsync(() => ToolTip.GetIsOpen(gutter) &&
                ToolTip.GetTip(gutter) is TextBlock { Text: "tracepoint at line 4; bookmark at line 4" });
            window.MouseMove(new Point(10, 40));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-gutter-colliding-markers-700.png", shell.ContentRoot)));

            editor.CaretOffset = 0;
            var fold = Assert.Single(folding.AllFoldings);
            fold.IsFolded = true;
            await UiTestHost.WaitForAsync(() => view.VisualLinesValid && view.GetVisualLine(1)?.LastDocumentLine.LineNumber == 5);
            foreach (var x in new[] { 1d, 7d, 13d })
            {
                Assert.Same(gutter, window.InputHitTest(Location(1, x)));
            }
            window.MouseMove(Location(1, 7));
            await UiTestHost.WaitForAsync(() => AutomationProperties.GetHelpText(gutter)?.Contains("tracepoint at line 4 inside fold", StringComparison.Ordinal) == true);
            var summary = AutomationProperties.GetHelpText(gutter);
            Assert.Contains("Paused at line 3 inside fold", summary);
            Assert.Equal(summary, AutomationProperties.GetHelpText(status));
            window.MouseMove(new Point(10, 40));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-gutter-folded-markers-700.png", shell.ContentRoot)));

            var scrollViewer = Assert.IsType<ScrollViewer>(editor.FindDescendantOfType<ScrollViewer>());
            scrollViewer.Offset = new Vector(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
            await UiTestHost.WaitForAsync(() => view.VisualLinesValid && view.GetVisualLine(1) is null);
            Assert.Equal(summary, AutomationProperties.GetHelpText(status));
            scrollViewer.Offset = default;
            await UiTestHost.WaitForAsync(() => view.VisualLinesValid && view.GetVisualLine(1) is not null);

            // The fold summary cannot toggle the hidden stop or reopen the fold.
            var header = Location(1, 7);
            window.MouseDown(header, MouseButton.Left);
            window.MouseUp(header, MouseButton.Left);
            if (vm.ToggleBreakpointCommand.ExecutionTask is { } gesture) await gesture;
            Assert.Equal(0, editor.CaretOffset);
            Assert.True(fold.IsFolded);
            Assert.Contains(3, document.BreakpointLines);
            Assert.Contains(4, document.TracepointLines);

            fold.IsFolded = false;
            await UiTestHost.WaitForAsync(() => view.VisualLinesValid && view.GetVisualLine(4)?.FirstDocumentLine.LineNumber == 4);
            window.MouseMove(Location(4, 7));
            await UiTestHost.WaitForAsync(() => AutomationProperties.GetHelpText(gutter) == "tracepoint at line 4; bookmark at line 4");
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

            Point Location(int line, double x) => gutter.TranslatePoint(new Point(x,
                view.GetVisualLine(line)!.VisualTop - view.VerticalOffset + 5), window)!.Value;
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task EmptyGutterSetsTheClickedLineWithoutMovingTheCaretAndF5StopsThere()
    {
        var root = Directory.CreateTempSubdirectory("psa-gutter-hit-");
        var token = TestContext.Current.CancellationToken;
        var script = Path.Combine(root.FullName, "gutter.ps1");
        var marker = Path.Combine(root.FullName, "ran.txt");
        var literal = marker.Replace("'", "''", StringComparison.Ordinal);
        try
        {
            await File.WriteAllTextAsync(script, $"$mode = 'North'\n'preflight'\nSet-Content -LiteralPath '{literal}' -Value 'ran' -NoNewline\n'complete'\n", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var vm = shell.ViewModel;
            await vm.OpenDocumentFromPathAsync(script, token);
            var document = vm.SelectedDocument!;
            var runspace = vm.SelectedRunspace!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            var view = editor.TextArea.TextView;
            var gutter = Assert.Single(editor.TextArea.LeftMargins.OfType<AbstractMargin>(), item => item.Name == "EditorMarkerGutter");
            await UiTestHost.WaitForAsync(() => document.ParseSummary == "Parse succeeded." && view.VisualLinesValid &&
                view.GetVisualLine(3) is not null && gutter.Bounds.Height > 0 && window.Bounds.Size == new Size(window.MinWidth, window.MinHeight));
            Assert.True(editor.TextArea.Focus());
            const int caretOffset = 3;
            editor.CaretOffset = caretOffset;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);

            var last = view.VisualLines.Last();
            var afterText = At(last.VisualTop + last.Height + 6);
            Assert.True(afterText.Y < gutter.TranslatePoint(new Point(0, gutter.Bounds.Height), window)!.Value.Y);
            Assert.Same(gutter, window.InputHitTest(afterText));
            Click(afterText, MouseButton.Left);
            Assert.Equal(caretOffset, editor.CaretOffset);
            var line = view.GetVisualLine(3)!;
            var emptyMarker = At(line.VisualTop + line.Height / 2);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Empty(runspace.Session.GetBreakpointSnapshot());
            Assert.Same(gutter, window.InputHitTest(emptyMarker));

            Click(emptyMarker, MouseButton.Left);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(3));
            var point = Assert.Single(runspace.Session.GetBreakpointSnapshot());
            Assert.Equal((script, 3), (point.Path, point.Line));
            Assert.Equal(caretOffset, editor.CaretOffset);
            Assert.True(editor.TextArea.IsFocused);

            PressF5();
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 3);
            Assert.False(File.Exists(marker));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-gutter-breakpoint-stop-700.png", shell.ContentRoot)));
            PressF5();
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
            Assert.Equal("ran", await File.ReadAllTextAsync(marker, token));

            await UiTestHost.WaitForAsync(() => view.VisualLinesValid && view.GetVisualLine(3) is not null);
            line = view.GetVisualLine(3)!;
            Click(At(line.VisualTop + line.Height / 2), MouseButton.Left);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Count == 0);
            Assert.Empty(runspace.Session.GetBreakpointSnapshot());

            Point At(double y) => gutter.TranslatePoint(new Point(gutter.Bounds.Width / 2, y - view.VerticalOffset), window)!.Value;

            void Click(Point location, MouseButton button)
            {
                window.MouseDown(location, button);
                window.MouseUp(location, button);
            }

            void PressF5()
            {
                window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
                window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
