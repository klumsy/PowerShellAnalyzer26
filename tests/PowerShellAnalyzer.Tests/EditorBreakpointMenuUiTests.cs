using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorBreakpointMenuUiTests
{
    [AvaloniaFact]
    public async Task OpensAtThePointerOrCaretAndCreatesNativeBreakpoints()
    {
        const string draft = """
            Write-Output 'before'
            ${global:psa Editor Value} = 1
            # Get-Item $psaEditorValue
            Write-Output "$psaEditorValue $(Get-Item)"
            """;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var document = shell.ViewModel.SelectedDocument!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        document.Text = draft;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var textView = editor.TextArea.TextView;
        await UiTestHost.WaitForAsync(() => editor.Text == draft && textView.VisualLinesValid);
        Assert.True(editor.TextArea.Focus());
        var variableOffset = draft.IndexOf("psa Editor Value", StringComparison.Ordinal) + 2;
        editor.CaretOffset = variableOffset;

        // A pointer request must use the clicked token, not the variable under the caret.
        Click(window, PointAt(draft.IndexOf("Write-Output", StringComparison.Ordinal) + 2), MouseButton.Right);
        var item = await FindMenuItemAsync("Break on Command");
        var popup = TopLevel.GetTopLevel(item)!;
        Click(popup, item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => textView.ContextMenu is null && runspace.Session.GetBreakpointSnapshot().Count == 1);

        // The same command text in a comment or an interpolation is not an editor breakpoint target.
        foreach (var offset in new[]
        {
            draft.IndexOf("Get-Item", StringComparison.Ordinal) + 2,
            draft.LastIndexOf("Get-Item", StringComparison.Ordinal) + 2
        })
        {
            Click(window, PointAt(offset), MouseButton.Right);
            await Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.Null(textView.ContextMenu);
        }

        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = variableOffset;
        Press(window, Key.Apps, PhysicalKey.ContextMenu);
        item = await FindMenuItemAsync("Break on Variable Write");
        Press(TopLevel.GetTopLevel(item)!, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => textView.ContextMenu is null && editor.TextArea.IsFocused);
        Assert.Single(runspace.Session.GetBreakpointSnapshot());

        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        item = await FindMenuItemAsync("Break on Variable Write");
        popup = TopLevel.GetTopLevel(item)!;
        for (var move = 0; !item.IsFocused && move <= textView.ContextMenu!.Items.Count; move++)
            Press(popup, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(item.IsFocused);
        Press(popup, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => textView.ContextMenu is null && runspace.Session.GetBreakpointSnapshot().Count == 2);

        var ct = TestContext.Current.CancellationToken;
        var events = await runspace.Session.ExecuteAsync(new ExecutionRequest("""
            Get-PSBreakpoint -Command Write-Output | ForEach-Object { "Command:$($_.Command)" }
            Get-PSBreakpoint -Variable 'psa Editor Value' | ForEach-Object { "Variable:$($_.Variable):$($_.AccessMode)" }
            """), ct);
        var outputs = new List<string>();
        await foreach (var sessionEvent in events.ReadAllAsync(ct))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(sessionEvent);
            if (sessionEvent is OutputReceivedEvent output)
            {
                outputs.Add(Assert.IsType<string>(output.Value));
            }
        }

        Assert.Equal(["Command:Write-Output", "Variable:psa Editor Value:Write"], outputs);
        Assert.Equal(draft, document.Text);
        Assert.Empty(document.BreakpointLines);

        Point PointAt(int offset)
        {
            textView.EnsureVisualLines();
            var location = editor.Document.GetLocation(offset);
            var point = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.TextMiddle) -
                textView.ScrollOffset + new Vector(2, 0);
            return textView.TranslatePoint(point, window)!.Value;
        }

        async Task<MenuItem> FindMenuItemAsync(string header)
        {
            await UiTestHost.WaitForAsync(() => textView.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, header) && item.Bounds.Width > 0));
            return Assert.Single(textView.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, header));
        }
    }

    private static void Click(TopLevel topLevel, Point point, MouseButton button)
    {
        topLevel.MouseMove(point);
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
    }

    private static void Press(TopLevel topLevel, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        topLevel.KeyPress(key, modifiers, physical, null);
        topLevel.KeyRelease(key, modifiers, physical, null);
    }
}
