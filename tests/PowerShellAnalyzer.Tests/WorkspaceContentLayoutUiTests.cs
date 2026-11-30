using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceContentLayoutUiTests
{
    [AvaloniaFact]
    public async Task ConsoleCommandBarAndEditorShareEdgesAndTabsMeetTheCode()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var workbenchHeight = window.Bounds.Height;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        await vm.OpenFolderAsync(scripts);
        await vm.OpenDocumentFromPathAsync(Path.Combine(scripts, "61-Command-Hover-Demo.ps1"), TestContext.Current.CancellationToken);
        runspace.CommandText = "Get-Date -Date '2026-03-14' | Select-Object DayOfWeek, Year";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1 &&
            vm.SelectedDocument?.ParseSummary == "Parse succeeded.");

        var center = Find<Grid>("CenterWorkbenchGrid");
        var resultTabs = Find<TabControl>("ResultTabControl");
        var console = Find<Border>("ConsoleSurface");
        var command = Find<TextBox>("CommandBox");
        var commandBar = Assert.IsType<Grid>(command.Parent);
        var transcript = Find<ListBox>("TranscriptHistoryList");
        var tabs = Find<TabControl>("DocumentTabs");
        var tabOverflow = Find<Button>("DocumentTabOverflow");
        var surface = Find<Border>("EditorSurface");
        var footer = Find<Grid>("EditorStatusBar");
        var editor = Find<TextEditor>("Editor");

        foreach (var width in new[] { 1440, 800 })
        {
            window.Width = width;
            await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Width - width) <= 1 &&
                surface.Bounds.Width > 0 && console.Bounds.Width > 0);
            var header = tabs.GetVisualDescendants().OfType<TabItem>().Single(tab => tab.IsSelected);
            var editorBounds = InCenter(surface);
            AssertCenterEdges();
            Assert.False(tabOverflow.IsEffectivelyVisible);
            Assert.All(tabs.GetVisualDescendants().OfType<TabItem>(), tab =>
            {
                Assert.InRange(InCenter(tab).Left, editorBounds.Left, editorBounds.Right);
                Assert.InRange(InCenter(tab).Right, editorBounds.Left, editorBounds.Right);
            });
            Assert.InRange(editorBounds.Top - InCenter(header).Bottom, 0, 1);
            Assert.InRange(InCenter(editor).Top - InCenter(header).Bottom, 0, 2);
            Assert.InRange(InCenter(footer).Top - editorBounds.Bottom, 0, 2);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"workspace-aligned-content-{width}.png", shell.ContentRoot)));
        }

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Width - window.MinWidth) <= 1 &&
            Math.Abs(window.Bounds.Height - window.MinHeight) <= 1);
        var compactHeader = tabs.GetVisualDescendants().OfType<TabItem>().Single(tab => tab.IsSelected);
        AssertCenterEdges();
        Assert.InRange(InCenter(surface).Top - InCenter(compactHeader).Bottom, 0, 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-aligned-content-minimum.png", shell.ContentRoot)));

        window.Width = 800;
        window.Height = workbenchHeight;
        await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Width - 800) <= 1 &&
            Math.Abs(window.Bounds.Height - workbenchHeight) <= 1);
        var dockedWidth = center.Bounds.Width;
        vm.ToggleFileExplorerCommand.Execute(null);
        await vm.TogglePropertyPaneCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => InCenter(surface).Width > dockedWidth);
        AssertCenterEdges();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-aligned-content-800-expanded.png", shell.ContentRoot)));

        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => resultTabs.SelectedIndex == (int)RunspaceWorkspaceTab.ResultsExplorer &&
            window.GetVisualDescendants().OfType<Grid>().Any(grid => grid.Name == "ResultsExplorerToolbar" && grid.IsEffectivelyVisible));
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        await UiTestHost.WaitForAsync(() => resultTabs.SelectedIndex == (int)RunspaceWorkspaceTab.Console &&
            TopLevel.GetTopLevel(console) == window && console.IsEffectivelyVisible);
        AssertAligned(InCenter(surface), InCenter(console));

        var tabHeader = tabs.GetVisualDescendants().OfType<TabItem>().Single(tab => tab.IsSelected);
        var headerBottom = InCenter(tabHeader).Bottom;
        Assert.True(editor.TextArea.Focus());
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        var find = Find<Border>("FindReplacePanel");
        await UiTestHost.WaitForAsync(() => find.IsEffectivelyVisible && InCenter(surface).Top > headerBottom + 2);
        Assert.InRange(InCenter(find).Top - headerBottom, 0, 2);
        Find<Button>("CloseFindReplaceButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => !find.IsEffectivelyVisible && InCenter(surface).Top <= headerBottom + 2);

        editor.Text = "Write-Output @; Write-Output @";
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.ParseIssues.Count == 2);
        var nextIssue = Find<Button>("NextParseIssueButton");
        nextIssue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.ActiveParseIssue is not null);
        Assert.InRange(InCenter(surface).Top - headerBottom, 0, 2);
        Assert.True(InCenter(nextIssue).Right < InCenter(surface).Right);

        T Find<T>(string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);
        Rect InCenter(Control control) => new(control.TranslatePoint(default, center)!.Value, control.Bounds.Size);
        void AssertCenterEdges()
        {
            var workbench = new Rect(center.Bounds.Size);
            AssertAligned(workbench, InCenter(console));
            AssertAligned(workbench, InCenter(transcript));
            AssertAligned(workbench, InCenter(commandBar));
            AssertAligned(workbench, InCenter(surface));
            AssertAligned(workbench, InCenter(editor));
            var blocks = transcript.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Name == "TranscriptBlockSurface").ToArray();
            Assert.NotEmpty(blocks);
            Assert.All(blocks, block => AssertAligned(workbench, InCenter(block)));
        }
    }

    private static void AssertAligned(Rect expected, Rect actual)
    {
        Assert.True(Math.Abs(actual.Left - expected.Left) <= 1 && Math.Abs(actual.Right - expected.Right) <= 1,
            $"Expected shared edges {expected.Left}, {expected.Right}; actual {actual.Left}, {actual.Right}.");
    }
}
