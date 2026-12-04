using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class HelpArticleFindUiTests
{
    private static readonly HelpContent Article = new(
        "Get-RelaySurvey", "Get-RelaySurvey", "Get-RelaySurvey", "Field Tools", "Function", null,
        "Find a coastal relay and inspect its signal reading.", ["Get-RelaySurvey [-Station] <string>"],
        ["Search the north transect or the south TRANSECT.", .. Enumerable.Repeat(
            "The station catalogue records its zone, commissioning date, and the unit used for signal strength.", 16)],
        [], [new("Survey a station", [], "Get-RelaySurvey -Station 'Transect B'", [])],
        [], [], [], [], null, "Duplicate raw text must not add a transect match.");

    [AvaloniaTheory]
    [InlineData(1180)]
    [InlineData(700)]
    public async Task FindsAndRevealsCurrentArticleMatchesWithoutTouchingTheDraft(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = width;
        window.Height = 700;
        var runspace = vm.SelectedRunspace!;
        vm.SelectedDocument!.Text = "# Keep the current script";
        runspace.HelpQuery = Article.Query;
        runspace.HelpContent = Article;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var scroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        var topic = workspace.FindControl<TextBox>("HelpQueryBox")!;
        var toolbar = workspace.FindControl<Grid>("HelpToolbar")!;
        var web = workspace.FindControl<Button>("HelpOnlineButton")!;
        var bar = workspace.FindControl<Border>("HelpFindBar");
        Assert.NotNull(bar);
        Assert.False(bar.IsVisible);
        await UiTestHost.WaitForAsync(() => scroll.IsEffectivelyVisible && scroll.Extent.Height > scroll.Viewport.Height + 100);
        Assert.Equal(width == 700, workspace.FindControl<PathIcon>("HelpOnlineIcon")!.IsEffectivelyVisible);
        Assert.InRange(web.TranslatePoint(new Rect(web.Bounds.Size).TopRight, toolbar)!.Value.X, 0, toolbar.Bounds.Width + 0.5);
        Assert.True(topic.Focus());
        Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        var input = workspace.FindControl<TextBox>("HelpFindInput")!;
        var status = workspace.FindControl<TextBlock>("HelpFindStatus")!;
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && input.IsFocused);
        var example = workspace.FindControl<StackPanel>("HelpExamplesSection")!.GetVisualDescendants()
            .OfType<SelectableTextBlock>().Single(control => control.IsEffectivelyVisible);
        example.SelectionStart = 0;
        example.SelectionEnd = 3;
        input.Text = "[-Station]";
        await UiTestHost.WaitForAsync(() => status.Text == "1 / 1");
        input.Text = "transect";
        await UiTestHost.WaitForAsync(() => status.Text == "1 / 3");
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => status.Text == "2 / 3");
        var paragraph = scroll.Offset.Y;
        Press(Key.F3, PhysicalKey.F3);
        await UiTestHost.WaitForAsync(() => status.Text == "3 / 3" && scroll.Offset.Y > paragraph + 50);
        var highlight = workspace.FindControl<HelpArticleMatchOverlay>("HelpFindHighlight")!;
        var code = Assert.IsType<SelectableTextBlock>(highlight.Target);
        Assert.Same(example, code);
        Assert.Equal("Transect", code.Text!.Substring(highlight.Start, highlight.Length));
        Assert.Equal((0, 3), (code.SelectionStart, code.SelectionEnd));
        Assert.False(highlight.IsHitTestVisible);
        Assert.InRange(code.TranslatePoint(code.TextLayout.HitTestTextPosition(highlight.Start).Center, scroll)!.Value.Y,
            0, scroll.Viewport.Height);
        Assert.True(bar.TranslatePoint(new Rect(bar.Bounds.Size).TopRight, toolbar)!.Value.X <= toolbar.Bounds.Width + 0.5);
        Assert.True(input.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"help-article-find-{width}.png", shell.ContentRoot)));
        Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => status.Text == "2 / 3" && Math.Abs(scroll.Offset.Y - paragraph) <= 1);
        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !bar.IsVisible && topic.IsFocused);
        Assert.Same(Article, runspace.HelpContent);
        Assert.Equal("# Keep the current script", vm.SelectedDocument.Text);
        Assert.Equal(Article.Query, runspace.HelpQuery);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(editor.FocusEditor());
        Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.FindControl<TextBox>("FindTextBox")?.IsFocused == true);
        Assert.False(bar.IsVisible);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task TopicNavigationAndRunspaceSwitchRetireTheQueryAndItsHighlight()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var first = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var topic = workspace.FindControl<TextBox>("HelpQueryBox")!;
        var bar = workspace.FindControl<Border>("HelpFindBar")!;
        var input = workspace.FindControl<TextBox>("HelpFindInput")!;
        var status = workspace.FindControl<TextBlock>("HelpFindStatus")!;
        var highlight = workspace.FindControl<HelpArticleMatchOverlay>("HelpFindHighlight")!;
        first.HelpContent = Article;
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
        await OpenAsync();
        input.Text = "transect";
        await UiTestHost.WaitForAsync(() => highlight.Target is not null);
        input.Text = "station";
        first.HelpContent = Article with { DescriptionParagraphs = ["Calibration is recorded on the maintenance sheet."], Examples = [] };
        await UiTestHost.WaitForAsync(() => !bar.IsVisible && highlight.Target is null);
        await OpenAsync();
        input.Text = "transect";
        await UiTestHost.WaitForAsync(() => status.Text == "No matches");
        input.Text = "Calibration";
        await UiTestHost.WaitForAsync(() => highlight.Target?.Text?.StartsWith("Calibration", StringComparison.Ordinal) == true);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        Assert.NotSame(first, second);
        second.HelpContent = Article;
        second.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
        await UiTestHost.WaitForAsync(() => !bar.IsVisible && highlight.Target is null);
        await OpenAsync();
        Assert.True(string.IsNullOrEmpty(input.Text));
        input.Text = "transect";
        await UiTestHost.WaitForAsync(() => status.Text == "1 / 3");
        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => !bar.IsVisible && highlight.Target is null);

        await vm.ToggleHelpTopicsCommand.ExecuteAsync("toggle");
        var filter = workspace.FindControl<TextBox>("HelpTopicsFilterBox")!;
        await UiTestHost.WaitForAsync(() => filter.IsEffectivelyVisible);
        Assert.True(workspace.FindControl<Button>("HelpTopicsButton")!.Focus());
        PressFind();
        await UiTestHost.WaitForAsync(() => filter.IsFocused);
        Assert.False(bar.IsVisible);

        async Task OpenAsync()
        {
            await UiTestHost.WaitForAsync(() => topic.IsEffectivelyVisible);
            Assert.True(topic.Focus());
            PressFind();
            await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && input.IsFocused);
        }

        void PressFind()
        {
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        }
    }

    [AvaloniaFact]
    public async Task MarksCappedMatchesAndKeepsKeyboardNavigationWithinTheIndexedRange()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = vm.SelectedRunspace!;
        runspace.HelpContent = Article with { DescriptionParagraphs = [new string('#', 4200)], Examples = [] };
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var topic = workspace.FindControl<TextBox>("HelpQueryBox")!;
        var input = workspace.FindControl<TextBox>("HelpFindInput")!;
        var status = workspace.FindControl<TextBlock>("HelpFindStatus")!;
        await UiTestHost.WaitForAsync(() => topic.IsEffectivelyVisible);
        Assert.True(topic.Focus());
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        input.Text = "#";
        await UiTestHost.WaitForAsync(() => status.Text == "1 / 4096+");
        window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => status.Text == "4096 / 4096+");
        window.Width = 700;
        var scroll = workspace.FindControl<ScrollViewer>("HelpArticleScrollViewer")!;
        var highlight = workspace.FindControl<HelpArticleMatchOverlay>("HelpFindHighlight")!;
        await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 700 &&
            workspace.FindControl<PathIcon>("HelpOnlineIcon")!.IsEffectivelyVisible && highlight.Target is { } block &&
            block.TranslatePoint(block.TextLayout.HitTestTextPosition(highlight.Start).Center, scroll) is { } p &&
            p.Y >= 0 && p.Y <= scroll.Viewport.Height);
        Assert.Equal("4096 / 4096+", status.Text);
        Assert.True(input.IsFocused);
    }
}
