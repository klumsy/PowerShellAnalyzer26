using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ReplHistorySearchUiTests
{
    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task SharedRefreshChordHonorsReplAndHistoryFocusWithAnOpenFolder(RawInputModifiers modifiers)
    {
        var folder = Directory.CreateTempSubdirectory("psa-history-gesture-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(folder.FullName);
            vm.AutoRefreshFileExplorer = false;
            await SubmitAsync(vm, "'older reading'");
            await SubmitAsync(vm, "'newer reading'");
            var box = Find<TextBox>(window, "CommandBox");
            var query = Find<TextBox>(window, "QuickHistoryQuery");
            var preview = Find<TextBlock>(window, "QuickHistoryPreview");
            Assert.True(vm.RefreshFileExplorerCommand.CanExecute(null));
            var refresh = vm.RefreshFileExplorerCommand.ExecutionTask;
            Assert.True(box.Focus());
            Press(window, Key.R, PhysicalKey.R, modifiers);
            Assert.True(query.IsFocused);
            Assert.Equal("'newer reading'", preview.Text);
            Press(window, Key.R, PhysicalKey.R, modifiers);
            Assert.Equal("'older reading'", preview.Text);
            Assert.Same(refresh, vm.RefreshFileExplorerCommand.ExecutionTask);
            Press(window, Key.Escape, PhysicalKey.Escape);

            var file = Path.Combine(folder.FullName, "added.ps1");
            File.WriteAllText(file, "# External addition");
            Assert.True(Find<AvaloniaEdit.TextEditor>(window, "Editor").TextArea.Focus());
            Press(window, Key.R, PhysicalKey.R, modifiers);
            await UiTestHost.WaitForAsync(() => vm.FileExplorerItems.Any(item => item.FullPath == file));
            Assert.NotSame(refresh, vm.RefreshFileExplorerCommand.ExecutionTask);
            Assert.False(query.IsEffectivelyVisible);
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task QuickHistoryArrowsAndRecallLeaveTheRunspaceIdleAndEscRestoresSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        const string older = "[pscustomobject]@{ Station = 'North Ridge'; LatencyMs = 42 }";
        const string newer = "[pscustomobject]@{ Station = 'North Harbor'\n    LatencyMs = 19 }";
        await SubmitAsync(vm, older);
        await SubmitAsync(vm, newer);
        await SubmitAsync(vm, "Get-Date -Format o");
        var execution = runspace.LatestExecutionRequestId;
        var transcript = runspace.TranscriptBlocks.Count;
        window.Width = 800;
        var box = Find<TextBox>(window, "CommandBox");
        var query = Find<TextBox>(window, "QuickHistoryQuery");
        var strip = Find<Border>(window, "QuickHistorySearch");
        var preview = Find<TextBlock>(window, "QuickHistoryPreview");
        var status = Find<TextBlock>(window, "QuickHistoryPosition");
        const string draft = "Get-Process | Select-Object -First 2";
        Assert.True(box.Focus());
        box.Text = draft;
        box.CaretIndex = 4;
        box.SelectionStart = box.SelectionEnd = 4;
        for (var i = 4; i < 11; i++) Press(window, Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        var originalCaret = box.CaretIndex;
        Assert.Equal("Process", box.SelectedText);

        Press(window, Key.R, PhysicalKey.R, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => query.IsFocused && !box.IsEffectivelyVisible);
        Assert.True(strip.IsEffectivelyVisible);
        Assert.Equal("Get-Date -Format o", preview.Text);
        window.KeyTextInput("not found");
        Assert.Equal("No matches", status.Text);
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(query.IsFocused);
        query.Text = string.Empty;
        window.KeyTextInput("nOrTh");
        Assert.Equal("1 of 2", status.Text);
        Assert.Equal(newer, preview.Text);
        Press(window, Key.R, PhysicalKey.R, RawInputModifiers.Control);
        Assert.Equal(older, preview.Text);
        Assert.Equal("2 of 2", status.Text);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(newer, preview.Text);
        var olderButton = Find<Button>(window, "QuickHistoryOlderButton");
        var newerButton = Find<Button>(window, "QuickHistoryNewerButton");
        await UiTestHost.WaitForAsync(() => olderButton.Bounds.Width > 0);
        Click(window, olderButton);
        Assert.Equal(older, preview.Text);
        Click(window, newerButton);
        Assert.Equal(newer, preview.Text);
        Assert.Equal(draft, runspace.CommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "quick-command-history.png", shell.ContentRoot)));

        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.True(box.IsFocused);
        Assert.Equal(draft, box.Text);
        Assert.Equal(4, box.SelectionStart);
        Assert.Equal(11, box.SelectionEnd);
        Assert.Equal(originalCaret, box.CaretIndex);

        var menuItem = window.FindControl<MenuItem>("QuickCommandHistoryMenuItem")!;
        Click(window, window.FindControl<MenuItem>("RunMenu")!);
        await UiTestHost.WaitForAsync(() => menuItem.IsEffectivelyVisible && menuItem.Bounds.Width > 0);
        Click(window, menuItem);
        await UiTestHost.WaitForAsync(() => query.IsFocused);
        window.KeyTextInput("north");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.True(box.IsFocused);
        Assert.Equal(newer, box.Text);
        Assert.Equal(newer.Length, box.CaretIndex);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.TranscriptBlocks.Count);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(draft, box.Text);
        Assert.Equal(originalCaret, box.CaretIndex);

        OpenFromMenu(window);
        window.KeyTextInput("north");
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LatestExecutionRequestId > execution);
        Assert.Equal(newer, runspace.LastExecutionScriptText);
    }

    [AvaloniaFact]
    public async Task QuickHistoryLosesItsExactScopeOnFocusTabRunspaceOrDraftChange()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var first = vm.SelectedRunspace!;
        await SubmitAsync(vm, "'first runspace command'");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        await SubmitAsync(vm, "'second runspace command'");
        var preview = Find<TextBlock>(window, "QuickHistoryPreview");
        var query = Find<TextBox>(window, "QuickHistoryQuery");
        var strip = Find<Border>(window, "QuickHistorySearch");

        OpenFromMenu(window);
        Assert.Equal("'second runspace command'", preview.Text);
        second.CommandText = "newer second draft";
        Assert.False(strip.IsVisible);
        Assert.Equal("newer second draft", second.CommandText);
        OpenFromMenu(window);
        vm.SelectedRunspace = first;
        Assert.False(strip.IsVisible);
        Assert.Equal(string.Empty, preview.Text);
        OpenFromMenu(window);
        Assert.Equal("'first runspace command'", preview.Text);
        query.Text = "second";
        Assert.Equal(string.Empty, preview.Text);
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
        Assert.False(strip.IsVisible);

        OpenFromMenu(window);
        Assert.True(query.IsFocused);
        Assert.True(Find<AvaloniaEdit.TextEditor>(window, "Editor").TextArea.Focus());
        await UiTestHost.WaitForAsync(() => !strip.IsVisible);
        Assert.Equal("newer second draft", second.CommandText);

        OpenFromMenu(window);
        Assert.True(query.IsFocused);
        vm.SelectedDocument!.Text = "Start-Sleep -Seconds 20";
        await vm.RunDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => first.IsBusy && !strip.IsVisible);
        OpenFromMenu(window);
        Assert.False(strip.IsVisible);
        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy);
    }

    private static T Find<T>(Window window, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);

    private static void OpenFromMenu(Window window) =>
        window.FindControl<MenuItem>("QuickCommandHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static async Task SubmitAsync(MainWindowViewModel vm, string text)
    {
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = text;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CaptureCommandHistory().Any(entry => entry.Text == text));
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
