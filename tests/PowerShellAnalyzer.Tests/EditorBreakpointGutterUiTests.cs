using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Editing;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorBreakpointGutterUiTests
{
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
