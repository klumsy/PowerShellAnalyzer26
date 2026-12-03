using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandPaletteUiTests
{
    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task KeyboardOpensAndCancelsWithoutChangingTheEditorContext(RawInputModifiers primary)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        document.Text = "$relay = 'North Pier'";
        var editor = shell.Window.GetVisualDescendants().OfType<DocumentEditorView>().Single(view => view.DataContext == document);
        document.CaretOffset = 5;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        var text = UiTestHost.FindRequiredDescendant<TextEditor>(editor);
        var selection = text.SelectedText;
        var caret = document.CaretOffset;

        var palette = await OpenAsync(window, primary);
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.True(model.HasMatches);
        Assert.DoesNotContain(model.Matches, match => match.Group == "Debug");
        palette.KeyTextInput("results csv");
        Assert.Equal("Export Grouped Results as CSV...", model.Selected!.Title);
        Assert.Contains("unavailable", model.Status, StringComparison.OrdinalIgnoreCase);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        Assert.True(palette.IsVisible);
        Assert.Equal("results csv", model.Query);

        Press(palette, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && editor.IsEditorFocused);
        Assert.Same(document, owner.SelectedDocument);
        Assert.Equal("$relay = 'North Pier'", document.Text);
        Assert.Equal(caret, document.CaretOffset);
        Assert.Equal(selection, text.SelectedText);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task MenuAndKeyboardUseTheExistingActionAndKeepRecentActionsFirst()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var before = shell.ViewModel.Documents.Count;
        var window = shell.Window;
        var menu = window.FindControl<MenuItem>("CommandPaletteMenuItem")!;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var palette = await GetPaletteAsync(window);
        palette.KeyTextInput("new file");
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("New File", model.Selected!.Title);
        Assert.Contains("N", model.Selected.Shortcut);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && shell.ViewModel.Documents.Count == before + 1);

        palette = await OpenAsync(window, RawInputModifiers.Control);
        model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("New File", model.Selected!.Title);
        Press(palette, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => model.Selected?.Title != "New File");
        Assert.True(palette.FindControl<TextBox>("PaletteQuery")!.IsFocused);
        Press(palette, Key.Escape, PhysicalKey.Escape);
        Assert.Equal(before + 1, shell.ViewModel.Documents.Count);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOpenPaletteCannotRunNewDraftTextOrRetargetAPeerRunspace(bool switchRunspace)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var original = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var peer = owner.SelectedRunspace!;
        owner.SelectedRunspace = original;
        original.CommandText = "'original command'";
        peer.CommandText = "'peer command'";
        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("run command");
        var view = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("Run Command", view.Selected!.Title);
        Assert.True(view.CanRun);
        if (switchRunspace) owner.SelectedRunspace = peer;
        else original.CommandText = "'changed while the palette was open'";

        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && owner.StatusText.Contains("context changed", StringComparison.Ordinal));
        foreach (var runspace in new[] { original, peer })
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task RunCommandExecutesTheUnchangedReplDraftOnce()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var runspace = owner.SelectedRunspace!;
        const string draft = "'Only from the palette'";
        runspace.CommandText = draft;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("run command");
        Assert.Equal("Run Command", Assert.IsType<CommandPaletteViewModel>(palette.DataContext).Selected!.Title);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && !runspace.IsBusy && runspace.LastExecutionScriptText == draft);
        Assert.Equal("Only from the palette", Assert.Single(runspace.ResultRows));
        Assert.Single(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(command.IsFocused);
    }

    [AvaloniaFact]
    public async Task OpensTheEstablishedChartReviewFromCapturedResults()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1260;
        window.Height = 810;
        var runspace = owner.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "[pscustomobject]@{Name='North Pier'; Uplink=78; Downlink=96}; " +
            "[pscustomobject]@{Name='High Ridge'; Uplink=53; Downlink=69}";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && owner.CanOpenGroupedResultChart);
        var execution = runspace.LatestExecutionRequestId;
        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("results");
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Contains(model.Matches, match => match is { Title: "Chart Grouped Results...", Available: true });
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(palette, "command-palette-results.png", shell.ContentRoot)));

        palette.FindControl<TextBox>("PaletteQuery")!.Text = "bubble chart";
        await UiTestHost.WaitForAsync(() => model.Selected is { Title: "Chart Grouped Results...", Available: true });
        var run = palette.FindControl<Button>("RunPaletteAction")!;
        await UiTestHost.WaitForAsync(() => run.IsEffectivelyEnabled && run.Bounds.Width > 0);
        var point = run.TranslatePoint(new Point(run.Bounds.Width / 2, run.Bounds.Height / 2), palette)!.Value;
        palette.MouseDown(point, MouseButton.Left);
        palette.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultChartWindow>().Any(dialog => dialog.IsVisible));
        var builder = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
        Assert.Equal("2 matching rows", Assert.IsType<ResultChartDraft>(builder.DataContext).Coverage);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Press(builder, Key.Escape, PhysicalKey.Escape);
    }

    private static Task<CommandPaletteWindow> OpenAsync(Window window, RawInputModifiers primary)
    {
        Press(window, Key.P, PhysicalKey.P, primary | RawInputModifiers.Shift);
        return GetPaletteAsync(window);
    }

    private static async Task<CommandPaletteWindow> GetPaletteAsync(Window window)
    {
        CommandPaletteWindow? palette = null;
        await UiTestHost.WaitForAsync(() => (palette = window.OwnedWindows.OfType<CommandPaletteWindow>().SingleOrDefault()) is { IsVisible: true } &&
            palette.FindControl<TextBox>("PaletteQuery")!.IsFocused);
        return palette!;
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }
}
