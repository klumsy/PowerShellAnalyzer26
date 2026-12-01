using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task OwnedLocalTreeReadsOnlyTheCapturedFrameAndFitsAtMinimumSize()
    {
        using var files = new ScriptFile("""
            function Inspect-StationReading {
                $reading = [pscustomobject]@{ Station = 'Inner relay'; Samples = @(24, [ordered]@{ Status = 'Stable'; Note = $null }) }
                $reading | Add-Member ScriptProperty Probe { $script:getterCalls++; throw 'Getter must not run' }
                $null = $reading
            }
            $script:getterCalls = 0
            $reading = [pscustomobject]@{ Station = 'Outer relay'; Samples = @('Caller value') }
            Inspect-StationReading
            if ($script:getterCalls -ne 0) { throw 'Inspection evaluated a getter' }
            "Getter calls: $script:getterCalls"
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var document = Assert.IsType<DocumentTabViewModel>(shell.ViewModel.SelectedDocument);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = editor.Document.GetLineByNumber(4).Offset;
        Press(shell.Window, Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([4]) &&
            !shell.ViewModel.ToggleBreakpointCommand.IsRunning);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry || debugger.CanReplace);
        Assert.True(debugger.CanResume, $"Expected the copied breakpoint, got {debugger.Status}: {debugger.Notice}");
        Assert.Equal(4, Assert.Single(debugger.Frames, frame => frame.IsActive).Line);
        var stop = debugger.StopId;
        var locals = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        var filter = window.FindControl<TextBox>("OwnedDebugLocalsFilter")!;
        filter.Text = "reading";
        var flyout = Assert.IsType<Flyout>(window.Resources["OwnedDebugLocalValueFlyout"]);
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(content, "OwnedDebugCapturedMembers");

        await OpenReadingAsync("Inner relay");
        Assert.Equal("Not read", Assert.Single(debugger.SelectedLocal!.Structure!.Members, member => member.Name == "Probe").Value);
        var samples = Assert.Single(debugger.SelectedLocal.Structure.Members, member => member.Name == "Samples");
        await ExpandAsync(samples);
        var map = Assert.Single(samples.Children, member => member.Name == "[1]");
        await ExpandAsync(map);
        var status = Assert.Single(map.Children, member => member.Name == "['Status']");
        var statusRow = await FindMemberAsync(status);
        ClickInRoot(statusRow);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, status));
        var popup = TopLevel.GetTopLevel(tree)!;
        popup.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal("Stable", await window.Clipboard!.TryGetTextAsync());
        Assert.Equal(stop, debugger.StopId);
        Assert.Equal(4, Assert.Single(debugger.Frames, frame => frame.IsActive).Line);
        var presenter = Assert.IsType<FlyoutPresenter>(tree.FindAncestorOfType<FlyoutPresenter>());
        var origin = window.PointToClient(presenter.PointToScreen(default));
        Assert.True(new Rect(window.ClientSize).Inflate(1).Contains(new Rect(origin, presenter.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-local-members-640.png", shell.ContentRoot)));

        var caller = Assert.Single(debugger.Frames, frame => !frame.IsActive && frame.Line == 8);
        debugger.SelectedFrame = caller;
        await UiTestHost.WaitForAsync(() => debugger.IsInspectingCaller && !flyout.IsOpen && content.DataContext is null);
        Assert.Equal(stop, debugger.StopId);
        await OpenReadingAsync("Outer relay");
        Assert.DoesNotContain(debugger.SelectedLocal!.Structure!.Members, member => member.Name == "Probe");
        var callerPopup = TopLevel.GetTopLevel(tree)!;
        callerPopup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && locals.IsKeyboardFocusWithin);
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => debugger.StopId is null &&
            window.FindControl<TextBox>("OwnedDebugOutput")!.Text?.Contains("Getter calls: 0", StringComparison.Ordinal) == true);

        async Task OpenReadingAsync(string station)
        {
            var reading = Assert.Single(debugger.VisibleLocals, local => local.Name == "reading");
            Assert.Contains(reading.Structure!.Members, member => member.Name == "Station" && member.Value == station);
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = locals.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(item => ReferenceEquals(item.DataContext, reading) && item.Bounds.Height > 0)) is not null);
            Click(window, row!);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && tree.IsKeyboardFocusWithin &&
                tree.SelectedItem is DebugCapturedLocalMember { Name: "Station" } item && item.Value == station);
        }

        async Task ExpandAsync(DebugCapturedLocalMember member)
        {
            var row = await FindMemberAsync(member);
            ClickInRoot(row);
            var popupRoot = TopLevel.GetTopLevel(row)!;
            popupRoot.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            await UiTestHost.WaitForAsync(() => row.IsExpanded);
        }

        async Task<TreeViewItem> FindMemberAsync(DebugCapturedLocalMember member)
        {
            TreeViewItem? row = null;
            await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(item => ReferenceEquals(item.DataContext, member) && item.IsEffectivelyVisible && item.Bounds.Height > 0)) is not null);
            return row!;
        }
    }

    private static void ClickInRoot(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, Math.Min(10, control.Bounds.Height / 2)), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }
}
