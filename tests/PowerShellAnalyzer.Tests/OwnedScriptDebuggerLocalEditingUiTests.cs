using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task OwnedLocalMemberEditorRefreshesTheStoredValueAndPinnedWatchWithoutRewritingHistory()
    {
        using var files = new ScriptFile("""
            $stations = [ordered]@{ 'east/relay' = [pscustomobject]@{ Reading = 41; State = 'Ready' } }
            $mirror = $stations
            "East relay: $($mirror['east/relay'].Reading)"
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.WatchExpression = "$stations['east/relay'].Reading";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var watch = Assert.Single(debugger.Watches);
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 1);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 2);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 3 && watch.Value == "41");
        var stop = (debugger.StopId, debugger.Location, debugger.SourceExcerpt);
        var recorded = debugger.CaptureStopHistory().ToArray();
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        window.FindControl<TextBox>("OwnedDebugLocalsFilter")!.Text = "stations";
        DataGridRow? local = null;
        await UiTestHost.WaitForAsync(() => (local = grid.GetVisualDescendants().OfType<DataGridRow>().SingleOrDefault(row =>
            row.DataContext is OwnedScriptDebuggerViewModel.Local { Name: "stations" })) is { Bounds.Height: > 0 });
        Click(window, local!);

        var flyout = Assert.IsType<Flyout>(window.Resources["OwnedDebugLocalValueFlyout"]);
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        var view = Button(window, "OwnedDebugViewLocalButton");
        Click(window, view);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(content, "OwnedDebugCapturedMembers");
        var set = UiTestHost.FindRequiredDescendant<Button>(content, "OwnedDebugSetLocalMember");
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && tree.SelectedItem is DebugCapturedLocalMember);
        Assert.False(set.IsEffectivelyVisible);
        var station = Assert.IsType<DebugCapturedLocalMember>(tree.SelectedItem);
        Assert.IsType<TreeViewItem>(tree.ContainerFromItem(station)).IsExpanded = true;
        var reading = Assert.Single(station.Children, member => member.Name == "Reading");
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
            ReferenceEquals(item.DataContext, reading) && item.IsEffectivelyVisible)) is { Bounds.Height: > 0 });
        ClickInRoot(row!);
        await UiTestHost.WaitForAsync(() => set.IsEffectivelyVisible && set.IsEffectivelyEnabled && ReferenceEquals(tree.SelectedItem, reading));
        var presenter = Assert.IsType<FlyoutPresenter>(tree.FindAncestorOfType<FlyoutPresenter>());
        var origin = window.PointToClient(presenter.PointToScreen(default));
        Assert.True(new Rect(window.ClientSize).Inflate(1).Contains(new Rect(origin, presenter.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-local-member-640.png", shell.ContentRoot)));
        ClickInRoot(set);

        DebuggerLocalValueWindow? dialog = null;
        await UiTestHost.WaitForAsync(() => (dialog = window.OwnedWindows.OfType<DebuggerLocalValueWindow>().SingleOrDefault())?
            .FindControl<TextBox>("VariableInput")?.IsFocused == true);
        var modal = dialog!;
        Assert.Equal("Set Property Value", modal.Title);
        Assert.Equal("$stations['east/relay'].Reading", modal.FindControl<TextBlock>("VariableName")!.Text);
        var input = modal.FindControl<TextBox>("VariableInput")!;
        Assert.Equal("41", input.SelectedText);
        modal.KeyTextInput("40 + 2");
        Click(modal, Button(modal, "ApplyLocalValueButton"));
        await UiTestHost.WaitForAsync(() => modal.FindControl<TextBlock>("VariableError")!.IsVisible);
        Assert.Equal("41", watch.Value);
        input.SelectAll();
        modal.KeyTextInput("42");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(modal, "owned-debugger-set-property.png", shell.ContentRoot)));
        Click(modal, Button(modal, "ApplyLocalValueButton"));
        await UiTestHost.WaitForAsync(() => !modal.IsVisible && watch.Value == "42");
        Assert.False(flyout.IsOpen);
        Assert.Same(debugger.SelectedLocal, grid.SelectedItem);
        Assert.Equal("42", debugger.SelectedLocal?.Structure?.Members.Single().Children.Single(member => member.Name == "Reading").Value);
        Assert.Equal((stop.StopId, stop.Location), (debugger.StopId, debugger.Location));
        Assert.Equal((stop.SourceExcerpt?.Text, stop.SourceExcerpt?.MarkedLine, stop.SourceExcerpt?.MarkedColumn),
            (debugger.SourceExcerpt?.Text, debugger.SourceExcerpt?.MarkedLine, debugger.SourceExcerpt?.MarkedColumn));
        Assert.Equal(recorded, debugger.CaptureStopHistory());
        Assert.True(watch.IsPinned);
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("East relay: 42", debugger.Output);
    }

    [AvaloniaFact]
    public async Task OwnedLocalsPencilStagesCollectionsAndRetiresTheEditorWhenSelectionChanges()
    {
        using var files = new ScriptFile("""
            $readings = [int[]]@(12, 17, 21)
            $prior = $readings
            "Updated: $($readings -join ','); prior: $($prior -join ',')"
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.WatchExpression = "$readings[0]";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var watch = Assert.Single(debugger.Watches);
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 1);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 2);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 3 && watch.Value == "12");
        var stop = debugger.StopId;
        var captures = debugger.CaptureStopHistory().ToArray();
        var filter = window.FindControl<TextBox>("OwnedDebugLocalsFilter")!;
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        var pencil = Button(window, "OwnedDebugSetLocalButton");

        var retired = await OpenCollectionAsync();
        Edit(retired, "50");
        debugger.LocalsFilter = "prior";
        await UiTestHost.WaitForAsync(() => !retired.IsVisible);
        Assert.Equal("12", watch.Value);

        var dialog = await OpenCollectionAsync();
        Assert.Equal("12", dialog.FindControl<TextBox>("CollectionValue")!.Text);
        Edit(dialog, "6 * 7");
        Click(dialog, Button(dialog, "CollectionApply"));
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("CollectionStatus")?.Text?.Contains("Int32", StringComparison.Ordinal) == true);
        Assert.Equal("12", watch.Value);
        Edit(dialog, "42");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "owned-debugger-collection-staged.png", shell.ContentRoot)));
        Click(dialog, Button(dialog, "CollectionApply"));
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && watch.Value == "42");
        Assert.Same(debugger.SelectedLocal, grid.SelectedItem);
        Assert.Equal("readings", debugger.SelectedLocal?.Name);
        Assert.Contains("42", debugger.SelectedLocal?.Value);
        Assert.Equal(stop, debugger.StopId);
        Assert.Equal(captures, debugger.CaptureStopHistory());
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("Updated: 42,17,21; prior: 12,17,21", debugger.Output);

        async Task<InspectorCollectionEditorWindow> OpenCollectionAsync()
        {
            filter.Text = "readings";
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(candidate =>
                candidate.DataContext is OwnedScriptDebuggerViewModel.Local { Name: "readings" })) is { Bounds.Height: > 0 });
            Click(window, row!);
            await UiTestHost.WaitForAsync(() => pencil.IsEffectivelyEnabled);
            Assert.Equal("Edit collection items", debugger.EditLocalLabel);
            Click(window, pencil);
            InspectorCollectionEditorWindow? editor = null;
            await UiTestHost.WaitForAsync(() => (editor = window.OwnedWindows.OfType<InspectorCollectionEditorWindow>().SingleOrDefault())?
                .FindControl<ListBox>("CollectionSlots")?.ContainerFromIndex(0) is { Bounds.Height: > 0 });
            return editor!;
        }

        static void Edit(Window editor, string value)
        {
            var input = editor.FindControl<TextBox>("CollectionValue")!;
            Assert.True(input.Focus());
            input.SelectAll();
            editor.KeyTextInput(value);
        }
    }

    [AvaloniaFact]
    public async Task OwnedLocalEditKeepsTheSamePausedStatementAndRefreshesPinnedWatchAtMinimumSize()
    {
        using var files = new ScriptFile("$reading = 41\n\"Reading: $reading\"\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.WatchExpression = "$reading";
        debugger.AddWatch();
        debugger.ToggleWatchPin();
        var watch = Assert.Single(debugger.Watches);
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 1);
        Click(window, Button(window, "OwnedDebugStepOver"));
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == 2 && watch.Value == "41");
        var stopId = debugger.StopId;
        var location = debugger.Location;
        var recorded = debugger.CaptureStopHistory().ToArray();
        var editButton = Button(window, "OwnedDebugSetLocalButton");
        Assert.False(editButton.IsEffectivelyEnabled);
        var filter = window.FindControl<TextBox>("OwnedDebugLocalsFilter")!;
        filter.Text = "reading";
        var grid = window.FindControl<DataGrid>("OwnedDebugLocals")!;
        DataGridRow? row = null;
        await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<DataGridRow>().SingleOrDefault(candidate =>
            candidate.DataContext is OwnedScriptDebuggerViewModel.Local { Name: "reading" })) is { Bounds.Height: > 0 });
        Click(window, row!);
        await UiTestHost.WaitForAsync(() => editButton.IsEffectivelyEnabled);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(filter.Bounds.Width >= 60);
        Assert.True(editButton.TranslatePoint(new Point(editButton.Bounds.Width, 0), window)!.Value.X <= window.ClientSize.Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-edit-local-640.png", shell.ContentRoot)));
        Click(window, editButton);
        DebuggerLocalValueWindow? editor = null;
        await UiTestHost.WaitForAsync(() => (editor = window.OwnedWindows.OfType<DebuggerLocalValueWindow>().SingleOrDefault())?
            .FindControl<TextBox>("VariableInput")?.IsFocused == true);
        var dialog = editor!;
        var input = dialog.FindControl<TextBox>("VariableInput")!;
        Assert.Equal("41", input.SelectedText);
        dialog.KeyTextInput("41 + 1");
        Click(dialog, Button(dialog, "ApplyLocalValueButton"));
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("VariableError")!.IsVisible);
        Assert.Equal("41", watch.Value);
        input.SelectAll();
        dialog.KeyTextInput("42");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "owned-debugger-set-literal.png", shell.ContentRoot)));
        Click(dialog, Button(dialog, "ApplyLocalValueButton"));
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && watch.Value == "42");
        Assert.Equal(("reading", "42"), (debugger.SelectedLocal?.Name, debugger.SelectedLocal?.Value));
        Assert.Same(debugger.SelectedLocal, grid.SelectedItem);
        Assert.Equal((stopId, location), (debugger.StopId, debugger.Location));
        Assert.Equal(recorded, debugger.CaptureStopHistory());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-local-refreshed-640.png", shell.ContentRoot)));
        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("Reading: 42", debugger.Output);
    }
}
