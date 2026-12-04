using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class StickyEditorScopesUiTests
{
    [AvaloniaFact]
    public async Task EachPaneRetainsContextAndKeyboardNavigationPreservesItsSibling()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 930;
        window.Height = 730;
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        document.Text = """
            #region @1 Field survey
            class SurveyReport {
                [string] Format() {
            """ + "\n" + string.Join('\n', Enumerable.Range(1, 65).Select(index =>
                $"        $reading{index:00} = 'Relay {index:00}'")) + "\n" + """
                    return $reading65
                }
            }
            #endregion

            #region @2 Dispatch
            function Send-Survey {
            """ + "\n" + string.Concat(Enumerable.Repeat("    Write-Output 'Ready for review'\n", 65)) + """
            }
            #endregion
            """ + new string('\n', 60) + "throw 'Scope navigation must not run the draft'";
        await owner.ParseDocumentCommand.ExecuteAsync(null);
        window.FindControl<MenuItem>("SplitEditorMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var host = UiTestHost.FindRequiredDescendant<DocumentEditorSplitView>(window);
        var left = host.GetNavigationPane(false);
        var right = host.GetNavigationPane(true);
        Assert.NotSame(left, right);
        var first = left.FindControl<TextEditor>("Editor")!;
        var second = right.FindControl<TextEditor>("Editor")!;
        var execution = owner.SelectedRunspace!.LatestExecutionRequestId;
        await UiTestHost.WaitForAsync(() => first.TextArea.TextView.VisualLinesValid && second.TextArea.TextView.VisualLinesValid);
        Assert.False(Trail(left).IsVisible);
        Assert.False(Trail(right).IsVisible);

        var leftLine = first.Document.GetLineByOffset(document.Text.IndexOf("$reading22", StringComparison.Ordinal)).LineNumber;
        var rightLine = second.Document.GetLineByOffset(document.Text.IndexOf("function Send-Survey", StringComparison.Ordinal)).LineNumber + 24;
        ShowTop(first, leftLine);
        Assert.True(right.FocusEditor());
        var origin = second.Document.GetLineByNumber(rightLine).Offset;
        second.CaretOffset = origin;
        ShowTop(second, rightLine);
        await UiTestHost.WaitForAsync(() => Names(left).SequenceEqual(["@1 Field survey", "SurveyReport", "Format"]) &&
            Names(right).SequenceEqual(["@2 Dispatch", "Send-Survey"]));
        var rightBounds = Trail(right).TranslatePoint(default, right)!.Value;
        var textBounds = second.TranslatePoint(default, right)!.Value;
        Assert.True(rightBounds.Y + Trail(right).Bounds.Height <= textBounds.Y);
        foreach (var pane in new[] { left, right })
        {
            var entries = Buttons(pane).ToArray();
            for (var index = 1; index < entries.Length; index++)
                Assert.True(entries[index - 1].Bounds.Right <= entries[index].Bounds.Left);
        }
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-sticky-scopes-compact.png", shell.ContentRoot)));
        window.Width = 1130;
        await UiTestHost.WaitForAsync(() => window.ClientSize.Width >= 1100 &&
            Names(left).Count() == 3 && Names(right).Count() == 2);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-sticky-scopes-split.png", shell.ContentRoot)));

        var target = Buttons(right).Last();
        var focus = window.FindControl<MenuItem>("FocusScopeTrailMenuItem")!;
        focus.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(target.IsFocused);
        window.KeyPress(Key.Left, default, PhysicalKey.ArrowLeft, null);
        Assert.True(Buttons(right).First().IsFocused);
        window.KeyPress(Key.Right, default, PhysicalKey.ArrowRight, null);
        Assert.True(target.IsFocused);
        window.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
        Assert.True(second.TextArea.IsFocused);
        Assert.Equal(origin, second.CaretOffset);
        var paletteMenu = window.FindControl<MenuItem>("CommandPaletteMenuItem")!;
        paletteMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<CommandPaletteWindow>().Any(item => item.IsVisible));
        var palette = Assert.Single(window.OwnedWindows.OfType<CommandPaletteWindow>());
        palette.KeyTextInput("focus scope trail");
        palette.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && target.IsFocused);
        window.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
        var nameOffset = document.Text.IndexOf("Send-Survey", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => second.CaretOffset == nameOffset && second.TextArea.IsFocused);
        Assert.Equal(0, first.CaretOffset);
        Assert.Equal(new[] { "@1 Field survey", "SurveyReport", "Format" }, Names(left));
        owner.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => second.CaretOffset == origin && second.TextArea.IsFocused);
        Assert.Equal(execution, owner.SelectedRunspace.LatestExecutionRequestId);

        owner.ApplyEditorAppearance(EditorAppearance.Default with { ShowStickyScopes = false });
        await UiTestHost.WaitForAsync(() => !Trail(left).IsVisible && !Trail(right).IsVisible);
        owner.ApplyEditorAppearance(EditorAppearance.Default);
        ShowTop(first, leftLine);
        await UiTestHost.WaitForAsync(() => Trail(left).IsVisible);
        var fold = first.TextArea.LeftMargins.OfType<FoldingMargin>().Single().FoldingManager.AllFoldings.First();
        fold.IsFolded = true;
        ShowTop(first, 1);
        await UiTestHost.WaitForAsync(() => !Trail(left).IsVisible);
        Assert.True(fold.IsFolded);
    }

    [AvaloniaFact]
    public async Task ReparseAndTabSwitchDisableOldLinksBeforePublishingNewOnes()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        document.Text = "function Get-OldName {\n" + string.Concat(Enumerable.Repeat("    Get-Date\n", 65)) + "}\n";
        await owner.ParseDocumentCommand.ExecuteAsync(null);
        var pane = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = pane.FindControl<TextEditor>("Editor")!;
        await UiTestHost.WaitForAsync(() => editor.TextArea.TextView.VisualLinesValid);
        ShowTop(editor, 23);
        await UiTestHost.WaitForAsync(() => Names(pane).SequenceEqual(["Get-OldName"]));
        var stale = Assert.Single(Buttons(pane));
        var editorY = editor.TranslatePoint(default, pane)!.Value.Y;
        document.Text = document.Text.Replace("OldName", "NewName", StringComparison.Ordinal);
        Assert.True(Trail(pane).IsVisible);
        Assert.False(stale.IsEffectivelyEnabled);
        Assert.Equal(editorY, editor.TranslatePoint(default, pane)!.Value.Y);
        stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, editor.CaretOffset);
        await owner.ParseDocumentCommand.ExecuteAsync(null);
        ShowTop(editor, 23);
        await UiTestHost.WaitForAsync(() => Names(pane).SequenceEqual(["Get-NewName"]));
        owner.NewDocumentCommand.Execute(null);
        var active = UiTestHost.FindRequiredDescendant<DocumentEditorSplitView>(shell.Window).ActiveEditor;
        Assert.False(Trail(active).IsVisible);
    }

    private static void ShowTop(TextEditor editor, int line)
    {
        var view = editor.TextArea.TextView;
        ((IScrollable)view).Offset = new Vector(0, view.GetVisualTopByDocumentLine(line) + 1);
    }

    private static Border Trail(DocumentEditorView pane) => pane.FindControl<Border>("StickyScopeTrail")!;
    private static IEnumerable<Button> Buttons(DocumentEditorView pane) =>
        pane.FindControl<Grid>("StickyScopeButtons")!.Children.OfType<Button>();
    private static IEnumerable<string> Names(DocumentEditorView pane) =>
        Buttons(pane).Select(button => ((TextBlock)button.Content!).Text!);
}
