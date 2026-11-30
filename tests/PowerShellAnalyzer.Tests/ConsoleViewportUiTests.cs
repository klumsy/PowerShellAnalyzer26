using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.Tests;

public sealed class ConsoleViewportUiTests
{
    [AvaloniaFact]
    public async Task ResizeKeepsTheLatestOutputVisibleWithoutStealingScrollback()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1440;
        window.Height = 1040;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var transcript = UiTestHost.FindRequiredDescendant<ListBox>(window, "TranscriptHistoryList");
        var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(transcript);
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(scroll);

        foreach (var label in new[] { "FIRST", "SECOND", "THIRD", "LATEST" })
        {
            runspace.CommandText = $"Write-Output '{label}-result'";
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
                runspace.TranscriptBlocks.LastOrDefault()?.OutputTranscriptText.Contains(label + "-result", StringComparison.Ordinal) == true);
        }

        var latest = runspace.SelectedTranscriptBlock;
        Assert.NotNull(latest);
        await UiTestHost.WaitForAsync(() => AtEnd() && LatestTextInViewport());
        Assert.InRange(MaxY(), 0, 1);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await UiTestHost.WaitForAsync(() => MaxY() > 80 && AtEnd() && LatestTextInViewport());
        Assert.Same(latest, runspace.SelectedTranscriptBlock);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "console-latest-output-minimum.png", shell.ContentRoot)));

        var wheelPoint = viewport.TranslatePoint(new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2), window)!.Value;
        window.MouseWheel(wheelPoint, new Vector(0, 2));
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y < MaxY() - 40);
        var oldOffset = scroll.Offset.Y;
        var oldViewportHeight = scroll.Viewport.Height;
        window.Height = window.MinHeight + 40;
        await UiTestHost.WaitForAsync(() => scroll.Viewport.Height > oldViewportHeight);
        Assert.InRange(scroll.Offset.Y, Math.Max(0, oldOffset - 1), oldOffset + 1);
        Assert.False(AtEnd());
        Assert.Same(latest, runspace.SelectedTranscriptBlock);

        double MaxY() => Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        bool AtEnd() => Math.Abs(scroll.Offset.Y - MaxY()) <= 1;
        bool LatestTextInViewport() => transcript.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            ReferenceEquals(text.DataContext, latest) && text.Text == "LATEST-result" &&
            text.TranslatePoint(default, viewport) is { } point &&
            point.Y >= 0 && point.Y + text.Bounds.Height <= viewport.Bounds.Height + 1);
    }
}
