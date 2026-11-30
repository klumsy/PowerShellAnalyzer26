using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerArrayPreviewUiTests
{
    [AvaloniaFact]
    public async Task OwnedLocalsOverflowStaysInTheCellAndCopyPreservesExactCapturedPreview()
    {
        const string preview = """["ready", "line\nbreak", "quoted \"word\"", "C:\\tmp", "prefix...", 6, 7, 8, ...] (10 items)""";
        const string source = """
            $samples = @('ready', "line`nbreak", 'quoted "word"', 'C:\tmp', 'prefix...', 6, 7, 8, 9, 10)
            $null = $samples
            """;
        using var script = new ScriptFile(source);
        var local = new DebugVariableInfo("samples", "System.Object[]", preview, null) { IsSummary = true };
        var frame = new DebugCallStackFrameInfo(0, "Fixture", script.Path, 2, 1, "", [local])
            { HasVerifiedLocalScope = true, DataTips = new DebugDataTipSnapshot(source, []) };
        var stop = new DebugStopInfo(script.Path, 2, 1, "Fixture", "Fixture", 0, [], [frame], [local]) { StopId = 42 };
        var launcher = new CapturedStopLauncher(stop);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        await shell.ViewModel.OpenDocumentFromPathAsync(script.Path, TestContext.Current.CancellationToken);
        shell.Window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
        debugger.Launch();
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        await UiTestHost.WaitForAsync(() => debugger.CanResume && FindText(grid, preview) is { Bounds.Width: > 0 });

        var value = FindText(grid, preview)!;
        var row = value.FindAncestorOfType<DataGridRow>()!;
        AssertFitsValueCell(value, grid);
        Assert.True(Assert.Single(value.TextLayout.TextLines).HasCollapsed);
        Click(window, value);
        var selectedFrame = debugger.SelectedFrame;
        Assert.Same(row.DataContext, debugger.SelectedLocal);
        Assert.True(grid.IsKeyboardFocusWithin);
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("unchanged");
        Copy(window, RawInputModifiers.Meta);
        Assert.Equal(string.Join(Environment.NewLine, "Name: samples", "Type: System.Object[]", $"Value: {preview}",
            "", "Frame: #0 Fixture", $"Source: {script.Path}", "Line: 2", "Column: 1", "Stop: 42"),
            await clipboard.TryGetTextAsync());
        Assert.Same(selectedFrame, debugger.SelectedFrame);
        Assert.Same(row.DataContext, grid.SelectedItem);
        Assert.Equal(42L, debugger.StopId);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-array-preview-640x480.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task PowerShellArrayPreviewReachesCompactLocalsCopyAndDataTipWithoutChangeClaim()
    {
        const string beforePreview = "[1, 2, 3, 4, 5, 6, 7, 8, ...] (10 items)";
        const string afterPreview = "[11, 2, 3, 4, 5, 6, 7, 8, ...] (10 items)";
        const int firstStop = 4;
        const int secondStop = 7;
        using var script = new ScriptFile("""
            function Invoke-ArrayPreviewFixture {
                $arrayPreview = [int[]](1..10)
                $scalarControl = 1
                $null = $arrayPreview
                $arrayPreview[0] = 11
                $scalarControl = 2
                $null = $arrayPreview
            }
            Invoke-ArrayPreviewFixture
            """);
        var ct = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1080;
        window.Height = 820;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(script.Path, ct);
        foreach (var line in new[] { firstStop, secondStop })
        {
            Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(script.Path, line, cancellationToken: ct));
        }

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop?.Line == firstStop);
        Assert.Equal(beforePreview, ArrayLocal().DisplayValue);
        Assert.True(ArrayLocal().VariableInfo.IsSummary);
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var filter = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
        Assert.True(filter.Focus());
        window.KeyTextInput("arrayPreview");
        await UiTestHost.WaitForAsync(() => FindText(grid, beforePreview) is { Bounds.Width: > 0 });
        var value = FindText(grid, beforePreview)!;
        AssertFitsValueCell(value, grid);
        Assert.True(Assert.Single(value.TextLayout.TextLines).HasCollapsed);
        Click(window, value);
        Assert.Same(ArrayLocal(), runspace.SelectedDebuggerLocal);
        Assert.True(grid.IsKeyboardFocusWithin);
        var firstCapture = runspace.CurrentDebuggerStop!;
        var firstFrame = runspace.SelectedCallStackFrame!;
        Copy(window, RawInputModifiers.Control);
        Assert.Equal(string.Join(Environment.NewLine, "Name: arrayPreview", "Type: System.Int32[]", $"Value: {beforePreview}",
            "", $"Frame: #{firstFrame.Index}", $"Function: {firstFrame.FunctionName}", $"Source: {script.Path}",
            $"Line: {firstStop}", $"Column: {firstCapture.Column}"), await window.Clipboard!.TryGetTextAsync());
        Assert.Same(firstCapture, runspace.CurrentDebuggerStop);
        Assert.Same(firstFrame, runspace.SelectedCallStackFrame);

        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        var statement = editor.Text.IndexOf("$null = $arrayPreview", StringComparison.Ordinal);
        Assert.True(statement >= 0);
        var location = editor.Document.GetLocation(statement + "$null = ".Length);
        editor.ScrollTo(location.Line, location.Column);
        var view = editor.TextArea.TextView;
        await UiTestHost.WaitForAsync(() =>
        {
            view.EnsureVisualLines();
            return view.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == location.Line);
        });
        var position = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) - view.ScrollOffset;
        window.MouseMove(view.TranslatePoint(position + new Vector(2, 0), window)!.Value);
        const string tipName = "DebuggerDataTipText";
        var expectedTip = $"$arrayPreview  [System.Int32[]] = {beforePreview}";
        await UiTestHost.WaitForAsync(() => FindText(window, expectedTip, tipName) is { Bounds.Width: > 0 });
        var tip = FindText(window, expectedTip, tipName)!;
        Assert.All(tip.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
        AssertFitsHorizontally(tip, window);
        await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-array-preview-datatip.png", shell.ContentRoot)));

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop?.Line == secondStop);
        Assert.Null(FindText(window, expectedTip, tipName));
        Assert.Equal(afterPreview, ArrayLocal().DisplayValue);
        Assert.False(ArrayLocal().HasChange);
        Assert.True(Assert.Single(runspace.DebuggerLocals, local => local.Name == "scalarControl").HasChange);
        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

        DebuggerVariableViewModel ArrayLocal() => Assert.Single(runspace.DebuggerLocals, local => local.Name == "arrayPreview");
    }

    private static TextBlock? FindText(Visual root, string text, string? name = null) => root.GetVisualDescendants()
        .OfType<TextBlock>().FirstOrDefault(label => label.Text == text && label.IsEffectivelyVisible && (name is null || label.Name == name));

    private static void AssertFitsValueCell(TextBlock value, DataGrid grid)
    {
        var cell = Assert.IsType<DataGridCell>(value.FindAncestorOfType<DataGridCell>());
        AssertFitsHorizontally(value, cell);
        AssertFitsHorizontally(cell, grid);
    }

    private static void AssertFitsHorizontally(Control child, Control parent)
    {
        var origin = Assert.IsType<Point>(child.TranslatePoint(default, parent));
        Assert.True(child.Bounds.Width > 0);
        Assert.InRange(origin.X, -1, parent.Bounds.Width - child.Bounds.Width + 1);
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void Copy(Window window, RawInputModifiers modifiers)
    {
        window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
        window.KeyRelease(Key.C, modifiers, PhysicalKey.C, null);
    }

    private sealed class ScriptFile : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-array-preview");

        public ScriptFile(string source)
        {
            Path = System.IO.Path.Combine(_root.FullName, "Array preview.ps1");
            File.WriteAllText(Path, source);
        }

        public string Path { get; }

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class CapturedStopLauncher(DebugStopInfo stop) : IOwnedScriptDebugLauncher, IOwnedScriptDebugInvocation
    {
        private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();

        public ChannelReader<SessionEvent> Events => _events.Reader;

        public Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
            IReadOnlyList<OwnedScriptBreakpoint> breakpoints, CancellationToken ownerCancellation)
        {
            _events.Writer.TryWrite(new DebuggerStoppedEvent(stop, DateTimeOffset.UtcNow));
            return Task.FromResult<IOwnedScriptDebugInvocation>(this);
        }

        public Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action) => Task.FromResult(false);

        public Task<bool> TryDetachAsync(long? stopId) => Task.FromResult(false);

        public ValueTask DisposeAsync()
        {
            _events.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
