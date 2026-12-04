using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class MultilineCommandDraftUiTests
{
    [AvaloniaFact]
    public async Task ShiftEnterComposesAndArrowKeysEditBeforeOneExactSubmission()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var (box, _) = Controls(window);
        Assert.Contains("Shift+Enter", Assert.IsType<string>(ToolTip.GetTip(box)));
        Assert.True(box.Focus());
        Assert.Null(ToolTip.GetTip(box));
        var compactHeight = box.Bounds.Height;
        var execution = runspace.LatestExecutionRequestId;
        string[] lines = ["$signalReport = @'", "North relay ready", "South relay staged", "'@", "$signalReport"];
        var expected = string.Join(Environment.NewLine, lines);
        window.KeyTextInput(lines[0]);
        foreach (var line in lines.Skip(1))
        {
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            window.KeyTextInput(line);
        }

        Assert.Equal(expected, box.Text);
        Assert.Equal(expected, runspace.CommandText);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        await UiTestHost.WaitForAsync(() => box.Bounds.Height >= compactHeight * 2);
        var finalCaret = box.CaretIndex;
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(finalCaret, box.CaretIndex);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.True(box.CaretIndex < finalCaret);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(expected, box.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "repl-multiline-command-draft.png", shell.ContentRoot)));

        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LatestExecutionRequestId > execution &&
            runspace.ResultRows.OfType<string>().Contains(string.Join(Environment.NewLine, lines[1..3])));
        Assert.Equal(expected, runspace.LastExecutionScriptText);
        await UiTestHost.WaitForAsync(() => string.IsNullOrEmpty(box.Text) && box.Bounds.Height == compactHeight);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(expected, box.Text);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(string.IsNullOrEmpty(box.Text));
        var token = TestContext.Current.CancellationToken;
        var events = await runspace.Session.ExecuteAsync(new ExecutionRequest("(Get-History -Count 1).CommandLine", AddToHistory: false), token);
        var history = new List<object?>();
        await foreach (var entry in events.ReadAllAsync(token))
            if (entry is ExecutionCompletedEvent completed) history.AddRange(completed.Summary.OutputObjects);
        Assert.Equal(expected, Assert.Single(history));
    }

    [AvaloniaFact]
    public async Task PastingMixedLineEndingsDoesNotExecuteOrDisplaceTheOtherRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var first = model.SelectedRunspace!;
        var (box, _) = Controls(window);
        Assert.True(box.Focus());
        var compactHeight = box.Bounds.Height;
        var execution = first.LatestExecutionRequestId;
        var pasted = string.Concat(Enumerable.Range(1, 18).Select(i => $"# item {i}" + (i % 2 == 0 ? "\n" : "\r\n"))) +
            "'Only runs when submitted'";

        await window.Clipboard!.SetTextAsync(pasted);
        Press(window, Key.V, PhysicalKey.V, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => box.Text == pasted);
        var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(box);
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y > 0 && scroll.Extent.Height > scroll.Viewport.Height);
        Assert.InRange(box.Bounds.Height, compactHeight * 2, compactHeight * 5);
        Assert.Equal(execution, first.LatestExecutionRequestId);
        Assert.Equal(pasted, first.CommandText);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.True(box.CaretIndex < pasted.Length);
        Assert.Equal(pasted, box.Text);

        await model.NewRunspaceCommand.ExecuteAsync(null);
        var second = model.SelectedRunspace!;
        Assert.NotSame(first, second);
        await UiTestHost.WaitForAsync(() => string.IsNullOrEmpty(box.Text) && box.Bounds.Height == compactHeight);
        second.CommandText = "'Other draft'";
        model.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => box.Text == pasted && box.Bounds.Height > compactHeight);
        Assert.Equal("'Other draft'", second.CommandText);
        Assert.DoesNotContain(first.TranscriptBlocks, block => block.HasCommandText);
        Assert.DoesNotContain(second.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task CompletionAndSignatureHelpAnchorToAnInteriorLineWithoutChangingOtherLines()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var (box, workspace) = Controls(window);
        var completion = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var signature = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        const string prefix = "# Fleet survey\n";
        const string suffix = " -Id $PID\n# keep this last line";
        Assert.True(box.Focus());
        box.Text = prefix + "Get-Pro" + suffix;
        box.CaretIndex = prefix.Length + "Get-Pro".Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => completion.IsOpen);
        AssertInteriorAnchor(completion);

        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => box.Text == prefix + "Get-Process" + suffix && !completion.IsOpen);
        box.CaretIndex = (prefix + "Get-Process -Id $PID").Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => signature.IsOpen);
        AssertInteriorAnchor(signature);
        Assert.Equal(prefix + "Get-Process" + suffix, box.Text);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "repl-multiline-signature.png", shell.ContentRoot)));

        void AssertInteriorAnchor(Popup popup)
        {
            var anchor = Assert.IsType<Avalonia.Rect>(popup.PlacementRect);
            Assert.True(anchor.Y > 2);
            Assert.True(anchor.Bottom < box.Bounds.Height - 2);
        }
    }

    private static (TextBox Box, RunspaceWorkspaceView Workspace) Controls(MainWindow window)
    {
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace);
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }
}
