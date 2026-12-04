using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandSyntaxPresenterUiTests
{
    [AvaloniaFact]
    public async Task RenderedCommandUsesEditorColorsAndStillSupportsCopyExecutionAndHistory()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1320;
        window.Height = 810;
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "CommandBox");
        var presenter = UiTestHost.FindRequiredDescendant<CommandSyntaxPresenter>(box);
        Assert.Equal(box.FontFamily, presenter.FontFamily);
        const string source = "$relay = 'North Pier'; Write-Output \"Relay: $relay\" # Dry run";
        Assert.True(box.Focus());
        window.KeyTextInput(source);
        Assert.Equal(source, shell.ViewModel.SelectedRunspace!.CommandText);
        Assert.Equal(source, RenderedText(presenter));
        AssertColor(presenter, "$relay", "#9CDCFE");
        AssertColor(presenter, "'North Pier'", "#CE9178");
        AssertColor(presenter, "Write-Output", "#DCDCAA");
        AssertColor(presenter, "# Dry run", "#6A9955");

        box.SelectAll();
        Assert.Equal(source, box.SelectedText);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(source, await window.Clipboard!.TryGetTextAsync());
        box.SelectionStart = box.SelectionEnd = box.CaretIndex = source.Length;
        var runspace = shell.ViewModel.SelectedRunspace!;
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LastExecutionScriptText == source);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(source, box.Text);
        AssertColor(presenter, "Write-Output", "#DCDCAA");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "repl-command-syntax.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task CompositionAndLongDraftsRetainNativeTextWithoutClippingTheCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 800;
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "CommandBox");
        var presenter = UiTestHost.FindRequiredDescendant<CommandSyntaxPresenter>(box);
        var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(box);
        Assert.True(box.Focus());
        box.Text = "$label = '";
        box.CaretIndex = box.Text.Length;
        const string composition = "\u65e5\u672c";
        presenter.PreeditText = composition;
        Assert.Equal(box.Text + composition, RenderedText(presenter));
        Assert.NotEqual(box.Text, RenderedText(presenter));
        Assert.Contains(Runs(presenter), run => run.Text.ToString().Contains(composition, StringComparison.Ordinal) &&
            run.Properties.TextDecorations is { Count: > 0 });
        presenter.PreeditText = null;
        AssertColor(presenter, "$label", "#9CDCFE");

        box.Text = "Write-Output '" + new string('r', CommandSyntaxPresenter.HighlightLimit) + "'";
        Assert.Equal(box.Text, RenderedText(presenter));
        Assert.DoesNotContain(Runs(presenter), run => (run.Properties.ForegroundBrush as ISolidColorBrush)?.Color == Color.Parse("#DCDCAA"));
        await UiTestHost.WaitForAsync(() => scroll.Extent.Width > scroll.Viewport.Width && scroll.Viewport.Width > 0);
        box.CaretIndex = box.Text.Length;
        await UiTestHost.WaitForAsync(() => scroll.Offset.X > 0);
        var caret = presenter.TextLayout.HitTestTextPosition(box.CaretIndex).TopLeft;
        var inScroll = presenter.TranslatePoint(caret, scroll)!.Value;
        Assert.InRange(inScroll.X, 0, scroll.Viewport.Width + 2);

        box.Text = "Get-Process # " + new string('r', 150);
        box.CaretIndex = box.Text.Length;
        AssertColor(presenter, "Get-Process", "#DCDCAA");
        await UiTestHost.WaitForAsync(() => scroll.Offset.X > 0 && scroll.Extent.Width > scroll.Viewport.Width);
        Assert.InRange(presenter.TranslatePoint(presenter.TextLayout.HitTestTextPosition(box.CaretIndex).TopLeft, scroll)!.Value.X,
            0, scroll.Viewport.Width + 2);

        var oneLineHeight = box.Bounds.Height;
        box.Text = "$relay = 'North Pier'\nWrite-Output $relay\nGet-Process";
        box.CaretIndex = box.Text.Length;
        await UiTestHost.WaitForAsync(() => box.Bounds.Height > oneLineHeight && scroll.Offset.Y == 0);
        AssertColor(presenter, "Get-Process", "#DCDCAA");

        box.Text = string.Concat(Enumerable.Repeat("# Keep this line\n", 12)) + "Get-Process";
        box.CaretIndex = box.Text.Length;
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y > 0);
        Assert.InRange(box.Bounds.Height, oneLineHeight * 2, oneLineHeight * 5);
        AssertColor(presenter, "Get-Process", "#DCDCAA");
    }

    private static ShapedTextRun[] Runs(CommandSyntaxPresenter presenter) => presenter.TextLayout.TextLines
        .SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().ToArray();

    private static string RenderedText(CommandSyntaxPresenter presenter) => string.Concat(Runs(presenter).Select(run => run.Text.ToString()));

    private static void AssertColor(CommandSyntaxPresenter presenter, string text, string expected) =>
        Assert.Contains(Runs(presenter), run => run.Text.ToString() == text &&
            (run.Properties.ForegroundBrush as ISolidColorBrush)?.Color == Color.Parse(expected));

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
