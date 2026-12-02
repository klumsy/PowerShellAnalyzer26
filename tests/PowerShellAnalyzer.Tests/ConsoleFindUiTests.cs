using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ConsoleFindUiTests
{
    [AvaloniaFact]
    public async Task SearchMenuRevealsConsoleAndRetiresAQueryWhenAnotherOutputTabOpens()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        window.Width = 800;
        var menu = window.FindControl<MenuItem>("WorkbenchSearchMenu")!;
        var action = window.FindControl<MenuItem>("FindConsoleOutputMenuItem")!;
        Click(window, menu);
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && action.IsEffectivelyVisible && action.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(action)!, action);
        var input = UiTestHost.FindRequiredDescendant<TextBox>(window, "ConsoleFindInput");
        var bar = UiTestHost.FindRequiredDescendant<Border>(window, "ConsoleFindBar");
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        Assert.Equal(RunspaceWorkspaceTab.Console, runspace.SelectedWorkspaceTab);
        Assert.InRange(bar.Bounds.Height, 20, 35);
        Assert.True(input.Bounds.Width > 80);
        window.KeyTextInput("old search");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        Assert.False(bar.IsVisible);
        Assert.Equal("", input.Text);

        static void Click(TopLevel root, Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task FindsCollapsedOutputAtTheExactLineAndKeepsItInViewDuringNewOutput()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        window.Width = 1120;
        window.Height = 820;
        await RunAsync("""
            $labels = 1..145 | ForEach-Object { 'Relay sample {0:D3}  |  nominal' -f $_ }
            $labels[71] = 'Route 072  |  ' + ('DEP' + 'OT NORTH') + '  |  RETRY'
            $labels -join [Environment]::NewLine
            """);
        var older = Assert.Single(runspace.TranscriptBlocks, block => block.OutputTranscriptText.Contains("DEPOT NORTH"));
        await RunAsync("Write-Warning ('DEP' + 'OT SOUTH')");
        var newer = Assert.Single(runspace.TranscriptBlocks, block => block.OutputTranscriptText.Contains("WARNING: DEPOT SOUTH"));
        older.IsExpanded = false;
        runspace.CommandText = "# unsubmitted draft";
        var execution = runspace.LatestExecutionRequestId;
        var transcript = UiTestHost.FindRequiredDescendant<ListBox>(window, "TranscriptHistoryList");
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(transcript);
        var input = Find<TextBox>("ConsoleFindInput");
        var bar = Find<Border>("ConsoleFindBar");
        var status = Find<TextBlock>("ConsoleFindStatus");
        Assert.True(transcript.Focus());
        Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("depot");
        await UiTestHost.WaitForAsync(() => status.Text == "2 / 2" && InViewport(newer));
        Assert.Equal("DEPOT", Highlight(newer)?.SelectedText);
        Assert.False(older.IsExpanded);

        Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => status.Text == "1 / 2" && InViewport(older));
        Assert.Equal("DEPOT", Highlight(older)?.SelectedText);
        Assert.True(older.IsExpanded);
        Assert.Same(older, runspace.SelectedTranscriptBlock);
        Assert.Equal("# unsubmitted draft", runspace.CommandText);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.True(input.IsFocused);
        await UiTestHost.CaptureAsync(window, "console-find-retained-output.png", shell.ContentRoot);

        await RunAsync("Write-Output ('DEP' + 'OT WEST')");
        await UiTestHost.WaitForAsync(() => status.Text == "1 / 3" && InViewport(older));
        Press(Key.F3, PhysicalKey.F3);
        await UiTestHost.WaitForAsync(() => status.Text == "2 / 3" && InViewport(newer));
        Press(Key.Escape, PhysicalKey.Escape);
        Assert.False(bar.IsVisible);
        Assert.True(transcript.IsFocused);
        Assert.Null(Highlight(newer));

        Press(Key.F, PhysicalKey.F, RawInputModifiers.Meta);
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("depot");
        await UiTestHost.WaitForAsync(() => status.Text == "3 / 3");
        await RunAsync("cls");
        await UiTestHost.WaitForAsync(() => status.Text == "No matches");
        Assert.Null(Highlight(older));
        Assert.Null(Highlight(newer));
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.False(bar.IsVisible);
        Assert.Equal("", input.Text);
        Assert.NotSame(runspace, vm.SelectedRunspace);

        async Task RunAsync(string command)
        {
            runspace.CommandText = command;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }

        T Find<T>(string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);
        SelectableTextBlock? Highlight(ConsoleTranscriptBlockViewModel block) =>
            transcript.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(text => text.Name == "TranscriptOutputText" &&
                ReferenceEquals(text.DataContext, block) && text.SelectionEnd > text.SelectionStart);

        bool InViewport(ConsoleTranscriptBlockViewModel block)
        {
            if (Highlight(block) is not { } text) return false;
            var location = text.TextLayout.HitTestTextPosition(text.SelectionStart);
            var relative = text.TranslatePoint(location.Position, viewport);
            return relative is { } point && point.Y >= -1 && point.Y + location.Height <= viewport.Bounds.Height + 1;
        }
    }
}
