using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
        var root = Find<Grid>("RootWorkbenchGrid");
        var resultTabs = Find<TabControl>("ResultTabControl");
        var console = Find<Border>("ConsoleSurface");
        var command = Find<TextBox>("CommandBox");
        var commandBar = Assert.IsType<Grid>(command.Parent);
        var transcript = Find<ListBox>("TranscriptHistoryList");
        var tabs = Find<TabControl>("DocumentTabs");
        var tabStrip = Find<Grid>("DocumentTabStrip");
        var tabDivider = Find<Border>("DocumentTabDivider");
        var tabOverflow = Find<Button>("DocumentTabOverflow");
        var surface = Find<Border>("EditorSurface");
        var footer = Find<Grid>("EditorStatusBar");
        var editor = Find<TextEditor>("Editor");
        var textView = editor.TextArea.TextView;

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
            await AssertTabToCodeAsync(header);
            Assert.InRange(InCenter(footer).Top - editorBounds.Bottom, 0, 2);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"workspace-compact-content-{width}.png", shell.ContentRoot)));
        }

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Width - window.MinWidth) <= 1 &&
            Math.Abs(window.Bounds.Height - window.MinHeight) <= 1);
        var compactHeader = tabs.GetVisualDescendants().OfType<TabItem>().Single(tab => tab.IsSelected);
        AssertCenterEdges();
        Assert.True(command.Bounds.Width >= commandBar.Bounds.Width / 2,
            $"The command input only had {command.Bounds.Width:0.#} of {commandBar.Bounds.Width:0.#} DIP.");
        foreach (var action in commandBar.Children.OfType<Button>().Where(child => child.Classes.Contains("command-action")))
        {
            Assert.True(action.IsEffectivelyVisible);
            Assert.Equal(HorizontalAlignment.Center, action.HorizontalContentAlignment);
            Assert.InRange(action.Bounds.Width, 34, 60);
        }
        await AssertTabToCodeAsync(compactHeader);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-compact-content-minimum.png", shell.ContentRoot)));

        window.Width = 800;
        window.Height = workbenchHeight;
        await UiTestHost.WaitForAsync(() => Math.Abs(window.Bounds.Width - 800) <= 1 &&
            Math.Abs(window.Bounds.Height - workbenchHeight) <= 1);
        vm.ToggleFileExplorerCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => center.TranslatePoint(default, root)?.X == 0);
        AssertCenterEdges();
        Assert.True(center.Bounds.Width < root.Bounds.Width);
        var propertiesButton = Find<Button>("PropertiesToolbarButton");
        Assert.True(propertiesButton.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => center.Bounds.Width == root.Bounds.Width);
        Assert.Equal(0, center.TranslatePoint(default, root)!.Value.X);
        AssertCenterEdges();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-edge-to-edge-800.png", shell.ContentRoot)));
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => Find<Border>("InspectorPane").IsEffectivelyVisible &&
            center.Bounds.Width < root.Bounds.Width);
        Assert.True(Find<ToggleButton>("InspectorPropertiesModeButton").IsChecked);
        AssertCenterEdges();
        var debuggerButton = Find<Button>("DebuggerPaneToolbarButton");
        var debuggerMode = Find<ToggleButton>("InspectorDebuggerModeButton");
        Assert.True(debuggerButton.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => debuggerMode.IsChecked == true);
        var inspectorWidth = center.Bounds.Width;
        Assert.True(propertiesButton.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => debuggerMode.IsChecked == false);
        Assert.Equal(inspectorWidth, center.Bounds.Width);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => center.Bounds.Width == root.Bounds.Width);
        Assert.True(debuggerButton.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => center.Bounds.Width < root.Bounds.Width && debuggerMode.IsChecked == true);
        window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        await UiTestHost.WaitForAsync(() => center.Bounds.Width == root.Bounds.Width);
        Assert.True(propertiesButton.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => center.Bounds.Width < root.Bounds.Width && debuggerMode.IsChecked == false);
        Assert.Equal("Property pane shown.", vm.StatusText);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => center.Bounds.Width == root.Bounds.Width);

        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => resultTabs.SelectedIndex == (int)RunspaceWorkspaceTab.ResultsExplorer &&
            window.GetVisualDescendants().OfType<Grid>().Any(grid => grid.Name == "ResultsExplorerToolbar" && grid.IsEffectivelyVisible));
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        await UiTestHost.WaitForAsync(() => resultTabs.SelectedIndex == (int)RunspaceWorkspaceTab.Console &&
            TopLevel.GetTopLevel(console) == window && console.IsEffectivelyVisible);
        AssertAligned(InCenter(surface), InCenter(console));

        // The asynchronous startup prompt can follow the execution in the transcript.
        var commandBlock = Assert.Single(runspace.TranscriptBlocks, block => block.CommandText.StartsWith("Get-Date ", StringComparison.Ordinal));
        transcript.ScrollIntoView(commandBlock);
        Border? entry = null;
        await UiTestHost.WaitForAsync(() => (entry = transcript.GetVisualDescendants().OfType<Border>()
            .SingleOrDefault(border => border.Name == "TranscriptBlockSurface" && ReferenceEquals(border.DataContext, commandBlock)))
            is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        var disclosure = UiTestHost.FindRequiredDescendant<Button>(entry!, "TranscriptDisclosureButton");
        var input = UiTestHost.FindRequiredDescendant<TextBlock>(entry!, "TranscriptInputText");
        Assert.True(input.IsEffectivelyVisible);
        await ClickDisclosureAsync();
        await UiTestHost.WaitForAsync(() => !input.IsEffectivelyVisible);
        await ClickDisclosureAsync();
        await UiTestHost.WaitForAsync(() => input.IsEffectivelyVisible);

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
        async Task ClickDisclosureAsync()
        {
            Point point = default;
            await UiTestHost.WaitForAsync(() =>
            {
                if (disclosure.TranslatePoint(new Point(disclosure.Bounds.Width / 2, disclosure.Bounds.Height / 2), window) is not { } centerPoint)
                {
                    return false;
                }
                point = centerPoint;
                var hit = window.InputHitTest(point) as Control;
                return ReferenceEquals(disclosure, hit) || ReferenceEquals(disclosure, hit?.FindAncestorOfType<Button>());
            });
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        async Task AssertTabToCodeAsync(TabItem header)
        {
            await UiTestHost.WaitForAsync(() => textView.VisualLinesValid && textView.GetVisualLine(1) is not null);
            var strip = InCenter(tabStrip);
            var divider = InCenter(tabDivider);
            Assert.InRange(strip.Height, 20, 24);
            AssertAligned(strip, divider);
            Assert.Equal(1, divider.Height);
            Assert.InRange(InCenter(header).Bottom - divider.Bottom, -1, 1);
            Assert.Equal(strip.Bottom, InCenter(editor).Top, 1);
            Assert.Equal(strip.Bottom, InCenter(textView).Top, 1);
            var underline = UiTestHost.FindRequiredDescendant<Border>(header, "PART_SelectedPipe");
            var underlineBottom = InCenter(underline).Bottom;
            Assert.True(Math.Abs(strip.Bottom - underlineBottom) < 0.5,
                $"Selected underline {InCenter(underline)} (margin {underline.Margin}) must meet the editor at {strip.Bottom}; tab {InCenter(header)}.");
            Assert.StartsWith("#region @1", editor.Document.GetText(editor.Document.GetLineByNumber(1)));
            Assert.Equal(0, textView.VerticalOffset, 1);
            var firstLine = textView.GetVisualLine(1)!;
            var firstLineTop = InCenter(textView).Top + firstLine.VisualTop - textView.VerticalOffset;
            Assert.InRange(firstLineTop - underlineBottom, 0, 2);
        }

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
            Assert.All(blocks, block =>
            {
                AssertAligned(workbench, InCenter(block));
                var title = UiTestHost.FindRequiredDescendant<TextBlock>(block, "TranscriptHeaderText");
                var body = UiTestHost.FindRequiredDescendant<TextBlock>(block, "TranscriptInputText");
                var button = UiTestHost.FindRequiredDescendant<Button>(block, "TranscriptDisclosureButton");
                Assert.InRange(InCenter(title).Left, 5, 7);
                if (body.IsEffectivelyVisible)
                {
                    Assert.Equal(InCenter(title).Left, InCenter(body).Left, 1);
                }
                Assert.InRange(InCenter(button).Right, workbench.Right - 3, workbench.Right);
                Assert.InRange(InCenter(button).Height, 22, 24);
            });
        }
    }

    [AvaloniaFact]
    public async Task LongTranscriptKeepsDisclosureBesideTheScrollbarWithoutAnOuterGutter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 800;
        window.Height = 680;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        if (vm.IsFileExplorerVisible)
        {
            vm.ToggleFileExplorerCommand.Execute(null);
        }
        if (vm.IsPropertyPaneVisible)
        {
            window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        }
        await vm.OpenDocumentFromPathAsync(Path.Combine(shell.ContentRoot, "scripts", "61-Command-Hover-Demo.ps1"),
            TestContext.Current.CancellationToken);

        const string commandText = "1..40 | ForEach-Object { 'Pipeline record {0:D2}' -f $_ }";
        runspace.CommandText = commandText;
        await vm.RunCommandCommand.ExecuteAsync(null);
        var transcript = UiTestHost.FindRequiredDescendant<ListBox>(window, "TranscriptHistoryList");
        var console = UiTestHost.FindRequiredDescendant<Border>(window, "ConsoleSurface");
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var strip = UiTestHost.FindRequiredDescendant<Grid>(window, "DocumentTabStrip");
        var scroll = Assert.Single(transcript.GetVisualDescendants().OfType<ScrollViewer>());
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && scroll.ScrollBarMaximum.Y > 10 &&
            vm.SelectedDocument?.ParseSummary == "Parse succeeded.");
        scroll.Offset = default;
        var row = Assert.Single(transcript.GetVisualDescendants().OfType<Border>(), border =>
            border.Name == "TranscriptBlockSurface" && border.DataContext is ConsoleTranscriptBlockViewModel block &&
            block.CommandText == commandText);
        var disclosure = UiTestHost.FindRequiredDescendant<Button>(row, "TranscriptDisclosureButton");
        var input = UiTestHost.FindRequiredDescendant<TextBlock>(row, "TranscriptInputText");
        var bar = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollBar>(), bar => bar.Orientation == Orientation.Vertical);
        await UiTestHost.WaitForAsync(() => Bounds(disclosure).Top >= Bounds(console).Top &&
            Bounds(disclosure).Bottom <= Bounds(console).Bottom && bar.IsEffectivelyVisible);
        window.MouseMove(new Point(Bounds(bar).Center.X, Bounds(disclosure).Center.Y));

        AssertAligned(Bounds(editor), Bounds(console));
        AssertAligned(Bounds(console), Bounds(transcript));
        Assert.Equal(Bounds(strip).Bottom, Bounds(editor.TextArea.TextView).Top, 1);
        Assert.InRange(Bounds(bar).Width, 11, 13);
        Assert.InRange(Bounds(bar).Left - Bounds(row).Right, 0, 1);
        Assert.InRange(Bounds(bar).Left - Bounds(disclosure).Right, 0, 3);
        Assert.Equal(Bounds(console).Right, Bounds(bar).Right, 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-full-width-long-transcript.png", shell.ContentRoot)));

        var disclosureBounds = Bounds(disclosure);
        var click = new Point(disclosureBounds.Right - 2, disclosureBounds.Center.Y);
        window.MouseDown(click, MouseButton.Left);
        window.MouseUp(click, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => !input.IsEffectivelyVisible && scroll.ScrollBarMaximum.Y == 0);
        AssertAligned(Bounds(console), Bounds(row));

        Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    }

    private static void AssertAligned(Rect expected, Rect actual)
    {
        Assert.True(Math.Abs(actual.Left - expected.Left) <= 1 && Math.Abs(actual.Right - expected.Right) <= 1,
            $"Expected shared edges {expected.Left}, {expected.Right}; actual {actual.Left}, {actual.Right}.");
    }
}
