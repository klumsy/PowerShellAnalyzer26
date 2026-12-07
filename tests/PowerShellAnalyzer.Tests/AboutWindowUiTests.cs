using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class AboutWindowUiTests
{
    [AvaloniaFact]
    public async Task HelpMenuShowsOneAboutWindowWithBuildVersionAndOriginalScreenshots()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var menu = shell.Window.FindControl<MenuItem>("AboutMenuItem")!;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var about = Assert.Single(shell.Window.OwnedWindows.OfType<AboutWindow>());
        await UiTestHost.WaitForAsync(() => about.IsVisible && about.Bounds.Width > 0);

        Assert.Equal("About PowerShell Analyzer", menu.Header);
        Assert.Equal("\u00a9 Karl Prosser 2006-2026", about.FindControl<TextBlock>("AboutCopyright")!.Text);
        var version = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+', 2)[0];
        Assert.Equal($"Version {version}", about.FindControl<TextBlock>("AboutVersion")!.Text);
        var text = string.Join(" ", about.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        foreach (var phrase in new[] { "20TH ANNIVERSARY", "MSH Analyzer, the first custom host for PowerShell", "Monad", "Jeffrey Snover", "Eddie Hadjes",
                     "ShellTools", "Tobias Weltner", "PowerShell Plus", "PowerShell ISE", "REPL", "Jupyter", "AI" })
        {
            Assert.Contains(phrase, text, StringComparison.Ordinal);
        }

        foreach (var name in new[] { "OriginalConsoleImage", "OriginalResultsImage" })
        {
            var image = about.FindControl<Image>(name)!;
            Assert.Equal(1440, Assert.IsAssignableFrom<Bitmap>(image.Source).PixelSize.Width);
            Assert.True(image.Bounds.Width > 0);
        }

        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Same(about, Assert.Single(shell.Window.OwnedWindows.OfType<AboutWindow>()));
        await UiTestHost.CaptureAsync(about, "about-powershell-analyzer.png", shell.ContentRoot);
        var scroll = about.FindControl<ScrollViewer>("AboutScroll")!;
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 1);

        about.Width = about.MinWidth;
        about.Height = about.MinHeight;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        about.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Empty(shell.Window.OwnedWindows.OfType<AboutWindow>());

        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var reopened = Assert.Single(shell.Window.OwnedWindows.OfType<AboutWindow>());
        Assert.NotSame(about, reopened);
        reopened.FindControl<Button>("CloseAboutButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(shell.Window.OwnedWindows.OfType<AboutWindow>());
    }
}
