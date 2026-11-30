using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorAddToWatchUiTests
{
    [AvaloniaFact]
    public async Task EditorContextAddsCapturedOrDeferredWatchesWithoutRunningTheExpression()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1080;
        window.Height = 840;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(DebuggerDataTipTests.ScriptPath, TestContext.Current.CancellationToken);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var textView = editor.TextArea.TextView;
        var source = document.Text;
        var variable = source.IndexOf("        $Shared", StringComparison.Ordinal) + 8;
        var member = source.IndexOf("$aTrap.ThrowingProperty", StringComparison.Ordinal);
        const string expression = "$aTrap.ThrowingProperty";
        Assert.True(member >= 0 && variable >= 8);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(DebuggerDataTipTests.ScriptPath,
            DebuggerDataTipTests.BreakpointLine, cancellationToken: TestContext.Current.CancellationToken));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => document.CurrentExecutionLine == DebuggerDataTipTests.BreakpointLine &&
            runspace.SelectedCallStackFrame?.FrameInfo.DataTips is not null && editor.Text == source);

        var stop = runspace.CurrentDebuggerStop;
        var active = runspace.SelectedCallStackFrame!;
        var caller = runspace.CallStackFrames.First(frame => frame.Index > active.Index && frame.FrameInfo.ScriptPath == document.SourcePath);
        var trap = Assert.IsType<DebuggerDataTipTrap>(runspace.DebuggerLocals.Single(local => local.Name == "aTrap").RawValue);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = member;
        var variableLocation = editor.Document.GetLocation(variable + 2);
        editor.ScrollTo(variableLocation.Line, variableLocation.Column);
        textView.EnsureVisualLines();
        var pointer = textView.GetVisualPosition(new TextViewPosition(variableLocation), VisualYPosition.TextMiddle) -
            textView.ScrollOffset + new Vector(2, 0);
        var pointerInWindow = textView.TranslatePoint(pointer, window)!.Value;
        Click(window, pointerInWindow, MouseButton.Right);
        var action = await FindActionAsync();
        Assert.Contains(textView.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Break on Variable Write"));
        var pointerOnScreen = window.PointToScreen(pointerInWindow);
        var menuOrigin = textView.ContextMenu.PointToScreen(default);
        Assert.InRange(menuOrigin.X - pointerOnScreen.X, -40, 40);
        Assert.InRange(menuOrigin.Y - pointerOnScreen.Y, -72, 32);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-editor-add-watch-menu.png", shell.ContentRoot)));
        ClickItem(action);
        await UiTestHost.WaitForAsync(() => runspace.WatchEntries.Count == 1 && editor.TextArea.IsFocused);
        var captured = Assert.Single(runspace.WatchEntries);
        Assert.Equal("$Shared", captured.Expression);
        Assert.Equal("inner", captured.DisplayValue);
        Assert.Equal(active.Index, captured.LastUpdatedFrameIndex);
        Assert.Equal(DebuggerWatchEvaluationState.Ready, captured.EvaluationState);
        Assert.Null(captured.RawValue);
        Assert.Equal(member, editor.CaretOffset);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        var watch = UiTestHost.FindRequiredDescendant<DebuggerToolView>(window);
        var watchGrid = watch.FindControl<DataGrid>("WatchList")!;
        var scroll = watch.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        await UiTestHost.WaitForAsync(() => watch.IsEffectivelyVisible && watchGrid.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, captured) && row.Bounds.Height > 0) is { } row &&
            scroll.FindDescendantOfType<ScrollContentPresenter>() is { } viewport &&
            row.TranslatePoint(default, viewport) is { } origin && origin.Y >= 0 && origin.Y + row.Bounds.Height <= viewport.Bounds.Height + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-editor-added-watch.png", shell.ContentRoot)));
        vm.EditWatchEntryCommand.Execute(captured);
        await UiTestHost.WaitForAsync(() => watch.FindControl<TextBox>("WatchExpressionInputBox")!.IsFocused);
        runspace.WatchExpressionInput = "unfinished watch edit";
        Assert.True(editor.TextArea.Focus());
        editor.Select(member, expression.Length);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        action = await FindActionAsync();
        var popup = TopLevel.GetTopLevel(action)!;
        if (!action.IsFocused)
        {
            Press(popup, Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.True(action.IsFocused);
        Press(popup, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => runspace.WatchEntries.Count == 2 && editor.TextArea.IsFocused);
        var deferred = Assert.Single(runspace.WatchEntries, entry => entry.Expression == expression);
        Assert.Equal(DebuggerWatchEvaluationState.Deferred, deferred.EvaluationState);
        Assert.Null(deferred.RawValue);
        Assert.Same(captured, runspace.EditingWatchEntry);
        Assert.Same(captured, runspace.SelectedWatchEntry);
        Assert.Equal("unfinished watch edit", runspace.WatchExpressionInput);
        Assert.Equal(expression, editor.SelectedText);
        Assert.Equal(0, trap.Calls);
        Assert.Equal(source, document.Text);
        Assert.Single(runspace.Session.GetBreakpointSnapshot());

        // An already visible menu cannot add to a different stopped frame.
        const string otherExpression = "${number}";
        editor.Select(source.IndexOf(otherExpression, StringComparison.Ordinal), otherExpression.Length);
        Press(window, Key.Apps, PhysicalKey.ContextMenu);
        action = await FindActionAsync();
        runspace.SelectedCallStackFrame = caller;
        await UiTestHost.WaitForAsync(() => textView.ContextMenu is null || !action.IsEffectivelyEnabled);
        if (textView.ContextMenu is { IsOpen: true })
        {
            ClickItem(action);
        }
        Assert.Equal(2, runspace.WatchEntries.Count);
        Assert.Equal(0, trap.Calls);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped && !runspace.IsBusy);

        async Task<MenuItem> FindActionAsync()
        {
            await UiTestHost.WaitForAsync(() => textView.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => item.Bounds.Width > 0 && Equals(item.Header, "Add to Watch")), timeoutMs: 2500);
            return Assert.Single(textView.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Add to Watch"));
        }
    }

    private static void ClickItem(MenuItem item)
    {
        var popup = TopLevel.GetTopLevel(item)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        Click(popup, point, MouseButton.Left);
    }

    private static void Click(TopLevel window, Point point, MouseButton button)
    {
        window.MouseMove(point);
        window.MouseDown(point, button);
        window.MouseUp(point, button);
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
