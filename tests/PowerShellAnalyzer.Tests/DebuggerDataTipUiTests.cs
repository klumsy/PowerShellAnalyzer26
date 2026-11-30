using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerDataTipUiTests
{
    [AvaloniaFact]
    public async Task PointerShowsPassiveFrameValuesAndDismissesOnContextChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var starter = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(DebuggerDataTipTests.ScriptPath, ct);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        var saved = document.Text;
        document.Text += "\n# Debug the unsaved buffer.";
        var executed = document.Text;
        document.CaretOffset = executed.IndexOf("$null = 0", StringComparison.Ordinal);
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == DebuggerDataTipTests.BreakpointLine);

        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        var inner = runspace.SelectedCallStackFrame;
        var outer = runspace.CallStackFrames.First(frame => frame.Index > inner!.Index && frame.FrameInfo.ScriptPath == document.SourcePath);
        var trap = Assert.IsType<DebuggerDataTipTrap>(runspace.DebuggerLocals.Single(local => local.Name == "aTrap").RawValue);

        await ShowAsync("        $Shared", 8, "$Shared  [System.String] = \"inner\"");
        // Capture the settled tooltip rather than an early frame of Fluent's fade-in.
        await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Assert.NotNull(VisibleTip(shell.Window));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-datatip.png", shell.ContentRoot)));
        await ShowAsync("; $aTrap;", 2, "$aTrap  [PowerShellAnalyzer.Tests.DebuggerDataTipTrap]");
        Assert.Equal(0, trap.Calls);

        await MoveAsync("$aTrap.ThrowingProperty", 0);
        Assert.Null(VisibleTip(shell.Window));
        await Task.Delay(TimeSpan.FromMilliseconds(700), ct);
        Assert.Null(VisibleTip(shell.Window));
        Assert.Equal(0, trap.Calls);

        await ShowAsync("        $Shared", 8, "$Shared  [System.String] = \"inner\"");
        runspace.SelectedCallStackFrame = outer;
        Assert.Null(VisibleTip(shell.Window));
        await ShowAsync("Invoke-DataTipFixture\n$shared", "Invoke-DataTipFixture\n".Length, "$shared  [System.String] = \"outer\"");

        vm.SelectedDocument = starter;
        Assert.Null(VisibleTip(shell.Window));
        vm.SelectedDocument = document;
        await ShowAsync("Invoke-DataTipFixture\n$shared", "Invoke-DataTipFixture\n".Length, "$shared  [System.String] = \"outer\"");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(runspace, vm.SelectedRunspace);
        Assert.Null(VisibleTip(shell.Window));
        vm.SelectedRunspace = runspace;
        runspace.SelectedCallStackFrame = inner;

        await ShowAsync("        $Shared", 8, "$Shared  [System.String] = \"inner\"");
        editor.Document.Insert(editor.Document.TextLength, "\n# Edit while paused.");
        Assert.Null(VisibleTip(shell.Window));
        await MoveAsync("        $Shared", 8);
        await Task.Delay(TimeSpan.FromMilliseconds(700), ct);
        Assert.Null(VisibleTip(shell.Window));

        document.Text = executed;
        await ShowAsync("        $Shared", 8, "$Shared  [System.String] = \"inner\"");
        runspace.CommandText = "Set-Variable -Scope 1 -Name shared -Value refreshed";
        await vm.RunCommandCommand.ExecuteAsync(null);
        Assert.Null(VisibleTip(shell.Window));
        await ShowAsync("        $Shared", 8, "$Shared  [System.String] = \"refreshed\"");
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        Assert.Null(VisibleTip(shell.Window));
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
        Assert.Equal(0, trap.Calls);
        Assert.Equal(saved, await File.ReadAllTextAsync(DebuggerDataTipTests.ScriptPath, ct));

        async Task ShowAsync(string anchor, int relative, string expected)
        {
            var pointer = await MoveAsync(anchor, relative);
            await UiTestHost.WaitForAsync(() => VisibleTip(shell.Window)?.Text == expected, timeoutMs: 2000);
            var tip = Assert.IsType<TextBlock>(VisibleTip(shell.Window));
            var topLeft = tip.TranslatePoint(default, shell.Window);
            Assert.NotNull(topLeft);
            Assert.InRange(topLeft.Value.X, pointer.X - tip.Bounds.Width, pointer.X + 32);
            Assert.InRange(topLeft.Value.Y, pointer.Y - tip.Bounds.Height - 32, pointer.Y + 48);
        }

        async Task<Point> MoveAsync(string anchor, int relative)
        {
            shell.Window.MouseMove(new Point(1, 1));
            var marker = editor.Text.IndexOf(anchor, StringComparison.Ordinal);
            Assert.True(marker >= 0);
            var location = editor.Document.GetLocation(marker + relative);
            editor.ScrollTo(location.Line, location.Column);
            await UiTestHost.WaitForAsync(() =>
            {
                var view = editor.TextArea.TextView;
                view.EnsureVisualLines();
                return view.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == location.Line);
            });
            var view = editor.TextArea.TextView;
            var position = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) - view.ScrollOffset;
            var point = view.TranslatePoint(position + new Vector(2, 0), shell.Window);
            Assert.NotNull(point);
            shell.Window.MouseMove(point.Value);
            return point.Value;
        }
    }

    private static TextBlock? VisibleTip(Window window) => window.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(text => text.Name == "DebuggerDataTipText" && text.IsEffectivelyVisible && text.Bounds.Width > 0);
}
