using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedDebuggerLocalValueUiTests
{
    private static readonly string Multiline = string.Join("\n", Enumerable.Range(1, 12)
        .Select(i => $"  Captured line {i}: \"{new string('x', 64)}\"  "));
    private const string ArrayPreview = """["ready", "line\nbreak", "quoted \"word\"", "C:\\tmp", 5, 6, 7, 8, ...] (10 items)""";

    [AvaloniaFact]
    public async Task ValueButtonShowsExactReadOnlyMultilineCaptureAtMinimumSize()
    {
        await using var fixture = await Fixture.OpenAsync();
        var (window, debugger, button) = (fixture.Window, fixture.Debugger, fixture.Button);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.False(debugger.CanViewLocalValue);
        Assert.False(button.IsEffectivelyEnabled);
        Click(window, button);
        Assert.False(fixture.Flyout.IsOpen);

        var local = await fixture.SelectLocalAsync("multiline");
        Assert.True(debugger.CanViewLocalValue);
        Assert.True(button.IsEffectivelyEnabled);
        AssertFitsInside(button, window);
        var frame = debugger.SelectedFrame;
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("previous clipboard contents");

        Click(window, button);
        var value = await fixture.FocusedValueAsync(local);
        Assert.Equal(Multiline, value.Text);
        Assert.True(value.IsReadOnly);
        var popup = TopLevel.GetTopLevel(value)!;
        AssertFitsInside(Assert.IsType<FlyoutPresenter>(value.FindAncestorOfType<FlyoutPresenter>()), window);
        value.SelectAll();
        Assert.Equal(Multiline, value.SelectedText);
        popup.KeyTextInput("must not overwrite the capture");
        Assert.Equal(Multiline, value.Text);
        Assert.Equal("previous clipboard contents", await clipboard.TryGetTextAsync());

        Press(popup, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !fixture.Flyout.IsOpen && button.IsFocused);
        Assert.Same(frame, debugger.SelectedFrame);
        Assert.Same(local, debugger.SelectedLocal);
        Assert.Same(local, fixture.Locals.SelectedItem);
        Assert.Equal(42L, debugger.StopId);
        Assert.Equal("previous clipboard contents", await clipboard.TryGetTextAsync());
    }

    [AvaloniaFact]
    public async Task EnterFromFocusedLocalsShowsOnlyTheBoundedPreviewAndEscapeRestoresFocus()
    {
        await using var fixture = await Fixture.OpenAsync();
        var (window, grid) = (fixture.Window, fixture.Locals);
        var local = await fixture.SelectLocalAsync("samples");
        Assert.True(fixture.Debugger.CanViewLocalValue);
        Assert.True(fixture.Filter.Focus());
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.False(fixture.Flyout.IsOpen);

        // Pointer-select the row to give the grid its real input focus, not a synthesized routed event.
        Assert.Same(local, await fixture.SelectLocalAsync("samples"));
        Assert.True(grid.IsKeyboardFocusWithin);
        var origin = Assert.IsAssignableFrom<InputElement>(window.FocusManager!.GetFocusedElement());
        Press(window, Key.Enter, PhysicalKey.Enter);
        var value = await fixture.FocusedValueAsync(local);
        Assert.Equal(ArrayPreview, value.Text);
        Assert.True(value.IsReadOnly);

        Press(TopLevel.GetTopLevel(value)!, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !fixture.Flyout.IsOpen && origin.IsFocused);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Same(local, grid.SelectedItem);
    }

    [AvaloniaFact]
    public async Task FilterFrameStopAndHideRetireTheOpenCaptureWithoutRetargetingIt()
    {
        await using var fixture = await Fixture.OpenAsync();
        var (window, debugger, flyout) = (fixture.Window, fixture.Debugger, fixture.Flyout);
        var first = await OpenSelectedPreviewAsync();
        // Invalidate the selection without clicking outside the flyout (which could light-dismiss it).
        debugger.LocalsFilter = "multiline";
        await AssertRetiredAsync();
        Assert.Equal("multiline", Assert.Single(debugger.VisibleLocals).Name);
        Assert.True(fixture.Locals.Focus());
        Assert.True(fixture.Locals.IsKeyboardFocusWithin);
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.False(flyout.IsOpen);
        debugger.LocalsFilter = string.Empty;
        Assert.Same(first, await OpenSelectedPreviewAsync());

        var caller = Assert.Single(debugger.Frames, frame => !frame.IsActive);
        debugger.SelectedFrame = caller;
        await AssertRetiredAsync();
        Assert.Same(caller, debugger.SelectedFrame);
        var callerLocal = await OpenSelectedPreviewAsync();
        Assert.Equal(first, callerLocal);
        Assert.NotSame(first, callerLocal);

        fixture.SendStop(43);
        await UiTestHost.WaitForAsync(() => debugger.StopId == 43);
        await AssertRetiredAsync();
        var nextStopLocal = await OpenSelectedPreviewAsync();
        Assert.Equal(callerLocal, nextStopLocal);
        Assert.NotSame(callerLocal, nextStopLocal);

        window.Hide();
        await UiTestHost.WaitForAsync(() => !window.IsVisible && !flyout.IsOpen);
        window.Show();
        window.Activate();
        await UiTestHost.WaitForAsync(() => window.IsVisible && fixture.Locals.IsEffectivelyVisible);
        Assert.False(flyout.IsOpen);
        Assert.Same(nextStopLocal, await OpenSelectedPreviewAsync());

        fixture.Emit(new DebuggerResumedEvent(DebugResumeActionKind.Continue, DateTimeOffset.UtcNow));
        await UiTestHost.WaitForAsync(() => debugger.StopId is null);
        await AssertRetiredAsync();

        async Task<OwnedScriptDebuggerViewModel.Local> OpenSelectedPreviewAsync()
        {
            var local = await fixture.SelectLocalAsync("samples");
            Assert.True(fixture.Locals.IsKeyboardFocusWithin);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(ArrayPreview, (await fixture.FocusedValueAsync(local)).Text);
            return local;
        }

        async Task AssertRetiredAsync()
        {
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
            Assert.Null(debugger.SelectedLocal);
            Assert.Null(fixture.Locals.SelectedItem);
            Assert.False(debugger.CanViewLocalValue);
            Assert.False(fixture.Button.IsEffectivelyEnabled);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingStepKeepsItsOpenCaptureUntilTheStopActuallyChanges(bool nextStopArrivesBeforeAcknowledgement)
    {
        await using var fixture = await Fixture.OpenAsync();
        var (window, debugger, flyout) = (fixture.Window, fixture.Debugger, fixture.Flyout);
        var local = await fixture.SelectLocalAsync("samples");
        Click(window, fixture.Button);
        var value = await fixture.FocusedValueAsync(local);

        // Do not click outside the flyout: its lifetime here is determined only by debugger events.
        var step = debugger.ResumeAsync(DebugResumeActionKind.StepOver);
        try
        {
            var request = await fixture.StepRequested.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.Equal((42L, DebugResumeActionKind.StepOver), request);
            Assert.False(step.IsCompleted);
            Assert.False(debugger.CanResume);
            Assert.True(debugger.CanViewLocalValue);
            Assert.Equal(42L, debugger.StopId);
            Assert.Same(local, debugger.SelectedLocal);
            Assert.True(flyout.IsOpen);
            Assert.Equal(ArrayPreview, value.Text);
            Assert.Same(local, value.DataContext);

            if (nextStopArrivesBeforeAcknowledgement)
            {
                fixture.SendStop(43);
                await UiTestHost.WaitForAsync(() => debugger.StopId == 43 && !flyout.IsOpen);
                Assert.False(step.IsCompleted);
                Assert.Null(debugger.SelectedLocal);
                Assert.False(debugger.CanViewLocalValue);
            }
        }
        finally
        {
            fixture.AcknowledgeStep(accepted: nextStopArrivesBeforeAcknowledgement);
            await step;
        }

        Assert.True(debugger.CanResume);
        if (nextStopArrivesBeforeAcknowledgement)
        {
            Assert.Equal(43L, debugger.StopId);
            Assert.False(flyout.IsOpen);
            var nextLocal = await fixture.SelectLocalAsync("samples");
            Assert.Equal(local, nextLocal);
            Assert.NotSame(local, nextLocal);
            Click(window, fixture.Button);
            Assert.Equal(ArrayPreview, (await fixture.FocusedValueAsync(nextLocal)).Text);
        }
        else
        {
            Assert.Equal(42L, debugger.StopId);
            Assert.True(flyout.IsOpen);
            Assert.Same(local, debugger.SelectedLocal);
            Assert.Same(value, await fixture.FocusedValueAsync(local));
        }
    }

    private static void AssertFitsInside(Control child, Window window)
    {
        var topLeft = window.PointToClient(child.PointToScreen(default));
        var bottomRight = window.PointToClient(child.PointToScreen(new Point(child.Bounds.Width, child.Bounds.Height)));
        Assert.True(bottomRight.X > topLeft.X && bottomRight.Y > topLeft.Y);
        Assert.InRange(topLeft.X, -1, window.ClientSize.Width);
        Assert.InRange(topLeft.Y, -1, window.ClientSize.Height);
        Assert.InRange(bottomRight.X, 0, window.ClientSize.Width + 1);
        Assert.InRange(bottomRight.Y, 0, window.ClientSize.Height + 1);
    }

    private static void Click(Window window, Control control)
    {
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var point = Assert.IsType<Point>(control.TranslatePoint(center, window));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel topLevel, Key key, PhysicalKey physicalKey)
    {
        topLevel.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        topLevel.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private const string SourcePath = "Captured locals.ps1";
        private readonly CaptureInvocation _invocation = new();

        private Fixture()
        {
            Debugger = new(_invocation, SourcePath, "'captured locals'\n", () => true,
                (_, _, _) => Task.FromResult<OwnedScriptDebuggerViewModel.BreakpointCapture?>(null),
                new PowerShellAnalyzer.Application.Services.CommandTextEditService())
                { CopyWorkspaceBreakpoints = false };
            Window = new OwnedScriptDebuggerWindow { Width = 640, Height = 480, DataContext = Debugger };
        }

        public OwnedScriptDebuggerWindow Window { get; }
        public OwnedScriptDebuggerViewModel Debugger { get; }
        public DataGrid Locals => Window.FindControl<DataGrid>("OwnedDebugLocals")!;
        public TextBox Filter => Window.FindControl<TextBox>("OwnedDebugLocalsFilter")!;
        public Button Button => Window.FindControl<Button>("OwnedDebugViewLocalButton")!;
        public Flyout Flyout => Assert.IsType<Flyout>(Window.Resources["OwnedDebugLocalValueFlyout"]);
        public Task<(long StopId, DebugResumeActionKind Action)> StepRequested => _invocation.StepRequested.Task;

        public void AcknowledgeStep(bool accepted) => _invocation.StepOutcome.SetResult(accepted);

        public static async Task<Fixture> OpenAsync()
        {
            var fixture = new Fixture();
            try
            {
                fixture.Window.Show();
                fixture.Window.Activate();
                fixture.Debugger.Launch();
                fixture.SendStop(42);
                await UiTestHost.WaitForAsync(() => fixture.Debugger.CanResume &&
                    fixture.Window.ClientSize == new Size(640, 480) && fixture.Button.Bounds.Width > 0);
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async Task<OwnedScriptDebuggerViewModel.Local> SelectLocalAsync(string name)
        {
            var local = Assert.Single(Debugger.VisibleLocals, item => item.Name == name);
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = Locals.GetVisualDescendants().OfType<DataGridRow>()
                .SingleOrDefault(item => item.IsEffectivelyVisible && item.Bounds.Height > 0 && ReferenceEquals(item.DataContext, local))) is not null);
            Click(Window, row!);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(Debugger.SelectedLocal, local) && Button.IsEffectivelyEnabled);
            Assert.Same(local, Locals.SelectedItem);
            return local;
        }

        public async Task<TextBox> FocusedValueAsync(OwnedScriptDebuggerViewModel.Local local)
        {
            var content = Assert.IsAssignableFrom<Control>(Flyout.Content);
            var value = UiTestHost.FindRequiredDescendant<TextBox>(content, "OwnedDebugCapturedValue");
            await UiTestHost.WaitForAsync(() => Flyout.IsOpen && value.IsFocused && value.Bounds.Height > 0);
            Assert.Same(local, content.DataContext);
            return value;
        }

        public void SendStop(long id)
        {
            DebugVariableInfo[] locals =
            [
                new("multiline", "System.String", Multiline, Multiline),
                new("samples", "System.Object[]", ArrayPreview, new[] { "not the captured preview" }) { IsSummary = true }
            ];
            var leaf = new DebugCallStackFrameInfo(0, "Leaf", SourcePath, 1, 1, "", locals) { HasVerifiedLocalScope = true };
            var caller = new DebugCallStackFrameInfo(1, "Caller", SourcePath, 2, 1, "", locals) { HasVerifiedLocalScope = true };
            Emit(new DebuggerStoppedEvent(new(SourcePath, 1, 1, "Leaf", "Leaf", 0, [], [leaf, caller], locals) { StopId = id },
                DateTimeOffset.UtcNow));
        }

        public void Emit(SessionEvent item) => _invocation.Emit(item);

        public async ValueTask DisposeAsync()
        {
            Window.ClosePermanently();
            await Debugger.DisposeAsync();
        }

        private sealed class CaptureInvocation : IOwnedScriptDebugLauncher, IOwnedScriptDebugInvocation
        {
            private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();

            public ChannelReader<SessionEvent> Events => _events.Reader;
            public TaskCompletionSource<(long StopId, DebugResumeActionKind Action)> StepRequested { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> StepOutcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Emit(SessionEvent item) => Assert.True(_events.Writer.TryWrite(item));

            public Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
                IReadOnlyList<OwnedScriptBreakpoint> breakpoints, CancellationToken ownerCancellation) =>
                Task.FromResult<IOwnedScriptDebugInvocation>(this);

            public Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action)
            {
                StepRequested.SetResult((stopId, action));
                return StepOutcome.Task;
            }

            public Task<bool> TryDetachAsync(long? stopId) => Task.FromResult(false);

            public ValueTask DisposeAsync()
            {
                _events.Writer.TryComplete();
                return ValueTask.CompletedTask;
            }
        }
    }
}
