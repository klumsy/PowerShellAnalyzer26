using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorWatchPinsUiTests
{
    private const string Leaf = "Invoke-WatchPinSample";
    private const string Expression = "$reading";
    private const int FirstLine = 4;
    private const int SecondLine = 6;
    private const string Pin = "Pin Watch in Editor";
    private const string Remove = "Remove Editor Pin";
    private const string WatchDraft = "$unfinishedWatch +";
    private const string ConsoleDraft = "Write-Output 'not submitted'";
    private const int ConsoleCaret = 12;
    private const string Source = """
        $reading = 9001
        function Invoke-WatchPinSample {
            $reading = 42
            $reading # The badge belongs after all the text on this line.
            $reading = 43
            $reading # A different breakpoint in the same function.
        }
        Invoke-WatchPinSample
        """;

    [AvaloniaFact]
    public async Task SavedScriptWatchPinUsesCurrentFrameAndOccurrenceWithoutSubmittingDrafts()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = Directory.CreateTempSubdirectory("psa-editor-watch-pins-");
        try
        {
            var path = Path.Combine(fixture.FullName, "watch-pins.ps1");
            await File.WriteAllTextAsync(path, Source, token);
            var savedBytes = await File.ReadAllBytesAsync(path, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: fixture.FullName);
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1280;
            window.Height = 840;
            window.SetInspectorPaneWidth(240);
            var owner = Assert.Single(vm.Runspaces);
            var session = Assert.IsType<PowerShellSession>(owner.Session);
            var otherDocument = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            var watch = UiTestHost.FindRequiredDescendant<DebuggerToolView>(window, "InspectorDebuggerView");
            var pinnedList = Assert.IsType<ListBox>(watch.FindControl<ListBox>("PinnedWatchList"));
            var callStack = Assert.IsType<ListBox>(watch.FindControl<ListBox>("CallStackList"));
            var watchInput = Assert.IsType<TextBox>(watch.FindControl<TextBox>("WatchExpressionInputBox"));
            var console = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
            Assert.Equal(Source, Editor().Text);

            await SetBreakpointAsync(FirstLine);
            await SetBreakpointAsync(SecondLine);
            Assert.Equal(2, session.GetBreakpointSnapshot().Count);
            Press(window, Key.F5, PhysicalKey.F5);
            var firstStop = await WaitForStopAsync(FirstLine);

            owner.WatchExpressionInput = WatchDraft;
            console.Text = ConsoleDraft;
            console.CaretIndex = ConsoleCaret;
            var firstTranscript = owner.ConsoleTranscript;
            PlaceCaret(FirstLine);
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
            Click(await FindMenuItemAsync(Pin));

            var wideBadge = await WaitForBadgeAsync("$reading = 42");
            AssertBadgeGeometry(wideBadge);
            var pinned = Assert.Single(owner.PinnedWatchEntries);
            Assert.Same(pinned, Assert.Single(owner.WatchEntries));
            Assert.Equal(Expression, pinned.Expression);
            Assert.Equal("42", pinned.DisplayValue);
            Assert.Null(pinned.RawValue);
            await AssertUnchangedAsync(firstStop, firstTranscript, ConsoleCaret);

            if (!watch.IsEffectivelyVisible)
            {
                Click(UiTestHost.FindRequiredDescendant<Button>(window, "InspectorDebuggerModeButton"));
            }
            await UiTestHost.WaitForAsync(() => pinnedList.IsEffectivelyVisible && pinnedList.Bounds.Height > 0);
            Assert.Same(pinned, Assert.Single(pinnedList.Items));
            pinnedList.BringIntoView();
            pinnedList.ScrollIntoView(0);
            var watchScroll = Assert.IsType<ScrollViewer>(watch.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer"));
            await UiTestHost.WaitForAsync(() => pinnedList.ContainerFromIndex(0) is ListBoxItem row &&
                row.IsEffectivelyVisible && row.Bounds.Height > 0 && ReferenceEquals(row.DataContext, pinned) &&
                watchScroll.FindDescendantOfType<ScrollContentPresenter>() is { } viewport &&
                row.TranslatePoint(default, viewport) is { } origin && origin.Y >= -1 &&
                origin.Y + row.Bounds.Height <= viewport.Bounds.Height + 1 &&
                row.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == Expression));

            var artifacts = Directory.CreateTempSubdirectory("psa-editor-watch-pins-artifacts-");
            wideBadge = await WaitForBadgeAsync("$reading = 42");
            await CaptureAsync("editor-watch-pin-first-stop.png");
            var wideViewport = Editor().TextArea.TextView.Bounds.Width;
            var wideBadgeWidth = wideBadge.Bounds.Width;
            window.Width = 700;
            await UiTestHost.WaitForAsync(() => Editor().TextArea.TextView.Bounds.Width < wideViewport);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (Badges().SingleOrDefault() is { } narrowBadge)
            {
                Assert.Equal("$reading = 42", BadgeText(narrowBadge));
                AssertBadgeGeometry(narrowBadge);
            }
            else
            {
                Assert.True(EndOfPinnedLine().X + wideBadgeWidth > Editor().TextArea.TextView.Bounds.Width,
                    "The badge disappeared even though the code and its full badge still fit.");
            }
            await CaptureAsync("editor-watch-pin-narrow.png");
            window.Width = 1280;
            await UiTestHost.WaitForAsync(() => Editor().TextArea.TextView.Bounds.Width >= wideViewport - 1);
            AssertBadgeGeometry(await WaitForBadgeAsync("$reading = 42"));

            PlaceCaret(FirstLine);
            Press(window, Key.F5, PhysicalKey.F5);
            var secondStop = await WaitForStopAsync(SecondLine, firstStop.StopId);
            var active = Assert.IsType<DebuggerCallStackFrameViewModel>(owner.SelectedCallStackFrame);
            AssertBadgeGeometry(await WaitForBadgeAsync("$reading = 43"));

            var caller = owner.CallStackFrames.First(frame => frame.Index > active.Index && frame.FrameInfo.ScriptPath == path);
            owner.SelectedCallStackFrame = caller;
            await AssertNoBadgeAsync();
            owner.SelectedCallStackFrame = active;
            await WaitForBadgeAsync("$reading = 43");

            vm.SelectedDocument = otherDocument;
            await UiTestHost.WaitForAsync(() => Editor().Text == otherDocument.Text);
            await AssertNoBadgeAsync();
            vm.SelectedDocument = document;
            await WaitForBadgeAsync("$reading = 43");

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            Assert.NotSame(owner, vm.SelectedRunspace);
            Assert.Same(document, vm.SelectedDocument);
            await AssertNoBadgeAsync();
            vm.SelectedRunspace = owner;
            Assert.Same(secondStop, owner.CurrentDebuggerStop);
            Assert.Same(active, owner.SelectedCallStackFrame);
            try
            {
                await UiTestHost.WaitForAsync(() => callStack.IsEffectivelyVisible && ReferenceEquals(active, callStack.SelectedItem));
                await WaitForBadgeAsync("$reading = 43");
            }
            catch (TimeoutException)
            {
                var view = Editor().TextArea.TextView;
                var output = TestContext.Current.TestOutputHelper;
                var projected = vm.GetEditorWatchPins(document).Select(tip => $"{tip.Expression} = {tip.DisplayValue}");
                var lines = view.VisualLinesValid
                    ? string.Join(", ", view.VisualLines.Select(line => line.FirstDocumentLine.LineNumber))
                    : "<invalid>";
                output?.WriteLine($"Owner selected: {ReferenceEquals(owner, vm.SelectedRunspace)}, document selected: {ReferenceEquals(document, vm.SelectedDocument)}, stop: {owner.CurrentDebuggerStop?.StopId}, frame: {owner.SelectedCallStackFrame?.FrameInfo.FunctionName}, text revision: {document.TextRevision}.");
                output?.WriteLine($"Projected pins: [{string.Join(", ", projected)}], rendered badges: [{string.Join(", ", Badges().Select(BadgeText))}], visible lines: {lines}, text view: {view.Bounds.Size}, scroll: {view.ScrollOffset}.");
                if (view.VisualLinesValid && view.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == FirstLine))
                {
                    output?.WriteLine($"Anchor line end relative to the viewport: {EndOfPinnedLine()}.");
                }
                await CaptureAsync("editor-watch-pin-runspace-return-failure.png");
                throw;
            }
            var secondTranscript = owner.ConsoleTranscript;
            var restoredConsoleCaret = console.CaretIndex;

            // The same expression on a different line does not own this pin.
            PlaceCaret(SecondLine);
            Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            var otherOccurrence = await FindMenuItemAsync(Pin);
            var otherMenu = Editor().TextArea.TextView.ContextMenu!;
            Assert.DoesNotContain(otherMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, Remove));
            Press(TopLevel.GetTopLevel(otherOccurrence)!, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !otherMenu.IsOpen);

            RightClickVariable(FirstLine);
            Click(await FindMenuItemAsync(Remove));
            await AssertNoBadgeAsync();
            Assert.Same(pinned, Assert.Single(owner.PinnedWatchEntries));
            Assert.Same(pinned, Assert.Single(pinnedList.Items));
            await AssertUnchangedAsync(secondStop, secondTranscript, restoredConsoleCaret);

            RightClickVariable(FirstLine);
            Click(await FindMenuItemAsync(Pin));
            await WaitForBadgeAsync("$reading = 43");
            Assert.Same(pinned, Assert.Single(owner.PinnedWatchEntries));
            var editor = Editor();
            editor.CaretOffset = editor.Document.TextLength;
            Assert.True(editor.TextArea.Focus());
            window.KeyTextInput(" # unsaved");
            Assert.True(document.IsDirty);
            Assert.NotEqual(Source, document.Text);
            await AssertNoBadgeAsync();
            Assert.Same(secondStop, owner.CurrentDebuggerStop);
            Assert.Equal(secondTranscript, owner.ConsoleTranscript);
            Assert.Equal(savedBytes, await File.ReadAllBytesAsync(path, token));

            Press(window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !owner.IsDebuggerStopped && !owner.IsBusy);
            await AssertNoBadgeAsync();

            DocumentEditorView EditorView() => UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            TextEditor Editor() => UiTestHost.FindRequiredDescendant<TextEditor>(EditorView());
            Canvas Overlay() => UiTestHost.FindRequiredDescendant<Canvas>(EditorView(), "EditorWatchPinOverlay");

            Border[] Badges() => Overlay().Children.OfType<Border>()
                .Where(badge => badge.Name == "EditorWatchPinBadge" && badge.IsEffectivelyVisible).ToArray();

            int VariableOffset(int line) => Editor().Document.GetLineByNumber(line).Offset + 6;

            void PlaceCaret(int line)
            {
                var editor = Editor();
                editor.Select(VariableOffset(line), 0);
                Assert.True(EditorView().FocusEditor());
            }

            async Task SetBreakpointAsync(int line)
            {
                PlaceCaret(line);
                Press(window, Key.F9, PhysicalKey.F9);
                await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(line));
            }

            async Task<DebugStopInfo> WaitForStopAsync(int line, long after = 0)
            {
                await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped && document.CurrentExecutionLine == line &&
                    owner.CurrentDebuggerStop is { } stop && stop.StopId > after && stop.Line == line &&
                    owner.SelectedCallStackFrame?.FrameInfo.DataTips?.SourceText == Source, timeoutMs: 12000);
                var stop = Assert.IsType<DebugStopInfo>(owner.CurrentDebuggerStop);
                Assert.Equal(path, stop.ScriptPath);
                Assert.False(stop.IsAttachedRunspace);
                Assert.False(stop.WasOwnedScriptBreakpoint);
                Assert.Contains(stop.Breakpoints, breakpoint => breakpoint.Kind == BreakpointKind.Line && breakpoint.Line == line);
                var frame = Assert.IsType<DebuggerCallStackFrameViewModel>(owner.SelectedCallStackFrame);
                Assert.Equal(stop.ActiveFrameIndex, frame.Index);
                Assert.Equal(Leaf, frame.FunctionName);
                Assert.True(frame.FrameInfo.HasVerifiedLocalScope);
                return stop;
            }

            async Task AssertUnchangedAsync(DebugStopInfo stop, string transcript, int consoleCaret)
            {
                Assert.Same(stop, owner.CurrentDebuggerStop);
                Assert.Equal(transcript, owner.ConsoleTranscript);
                Assert.Equal(WatchDraft, owner.WatchExpressionInput);
                Assert.Equal(WatchDraft, watchInput.Text);
                Assert.Equal(ConsoleDraft, owner.CommandText);
                Assert.Equal(ConsoleDraft, console.Text);
                Assert.Equal(consoleCaret, console.CaretIndex);
                Assert.Equal(Source, document.Text);
                Assert.Equal(Source, Editor().Text);
                Assert.False(document.IsDirty);
                Assert.Equal(savedBytes, await File.ReadAllBytesAsync(path, token));
            }

            async Task<MenuItem> FindMenuItemAsync(string header)
            {
                var view = Editor().TextArea.TextView;
                await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
                    menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, header) && item.Bounds.Width > 0));
                var item = Assert.Single(view.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, header));
                Assert.True(item.IsEffectivelyEnabled);
                return item;
            }

            void RightClickVariable(int line)
            {
                PlaceCaret(line);
                var editor = Editor();
                var view = editor.TextArea.TextView;
                var location = editor.Document.GetLocation(VariableOffset(line));
                editor.ScrollTo(location.Line, location.Column);
                view.EnsureVisualLines();
                var point = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) -
                    view.ScrollOffset + new Vector(1, 0);
                var target = view.TranslatePoint(point, window)!.Value;
                window.MouseMove(target);
                window.MouseDown(target, MouseButton.Right);
                window.MouseUp(target, MouseButton.Right);
            }

            async Task<Border> WaitForBadgeAsync(string text)
            {
                await UiTestHost.WaitForAsync(() => Badges().Any(badge => BadgeText(badge) == text && badge.Bounds.Width > 0));
                var badge = Assert.Single(Badges());
                Assert.Equal(text, BadgeText(badge));
                return badge;
            }

            async Task AssertNoBadgeAsync()
            {
                // Flush the deferred overlay redraw, not just the synchronous clear.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Empty(Badges());
            }

            Point EndOfPinnedLine()
            {
                var editor = Editor();
                var view = editor.TextArea.TextView;
                var end = editor.Document.GetLineByNumber(FirstLine).EndOffset;
                return view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(end)),
                    VisualYPosition.TextMiddle) - view.ScrollOffset;
            }

            void AssertBadgeGeometry(Border badge)
            {
                var view = Editor().TextArea.TextView;
                Assert.False(Overlay().IsHitTestVisible);
                var origin = badge.TranslatePoint(default, view)!.Value;
                var bounds = new Rect(origin, badge.Bounds.Size);
                var end = EndOfPinnedLine();
                Assert.True(bounds.Left > end.X, $"Badge {bounds} overlaps the code ending at {end}.");
                Assert.InRange(bounds.Center.Y, end.Y - 2, end.Y + 2);
                Assert.InRange(bounds.Right, bounds.Left, view.Bounds.Width + 1);
                Assert.InRange(bounds.Top, -1, view.Bounds.Height);
                Assert.InRange(bounds.Bottom, bounds.Top, view.Bounds.Height + 1);
            }

            async Task CaptureAsync(string fileName)
            {
                var screenshot = await UiTestHost.CaptureAsync(window, fileName, artifacts.FullName);
                Assert.True(new FileInfo(screenshot).Length > 0);
                TestContext.Current.TestOutputHelper?.WriteLine($"Headless screenshot: {screenshot}");
            }
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static string? BadgeText(Border badge) => Assert.IsType<TextBlock>(badge.Child).Text;

    private static void Click(Control control)
    {
        var target = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, target)!.Value;
        target.MouseMove(point);
        target.MouseDown(point, MouseButton.Left);
        target.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel target, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        target.KeyPress(key, modifiers, physicalKey, null);
        target.KeyRelease(key, modifiers, physicalKey, null);
    }
}
