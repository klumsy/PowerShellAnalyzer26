using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class NestedInspectorEditUiTests
{
    [AvaloniaFact]
    public async Task EditsNestedActiveLocalFromPropertiesAndKeepsTheStopAndPinnedWatch()
    {
        using var file = new NestedInspectorEditIntegrationTests.PausedScript();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        var token = TestContext.Current.CancellationToken;
        window.Width = 1060;
        window.Height = 760;
        window.SetInspectorPaneWidth(282);
        owner.IsFileExplorerVisible = false;
        await owner.OpenDocumentFromPathAsync(file.Path, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(file.Path, file.StopLine, cancellationToken: token));
        await owner.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is { Index: 0 });
        var stop = runspace.CurrentDebuggerStop;
        var frame = runspace.SelectedCallStackFrame;
        var transcript = runspace.ConsoleTranscript;

        runspace.WatchExpressionInput = "$psaRoot.Items[0].Timeout";
        await owner.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        var watch = Assert.Single(runspace.WatchEntries);
        watch.IsPinned = true;
        Assert.Equal("7", watch.DisplayValue);
        runspace.SelectedDebuggerLocal = Assert.Single(runspace.DebuggerLocals, local => local.Name == "psaRoot");
        Click(window.FindControl<ToggleButton>("InspectorPropertiesModeButton")!);
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        await UiTestHost.WaitForAsync(() => runspace.InspectionRequest is null && list.IsEffectivelyVisible &&
            runspace.InspectedTarget is { SourceKind: "Debugger local", DetailText: "psaRoot" });
        var target = runspace.InspectedTarget;
        var items = Assert.Single(runspace.InspectorEntries, entry => entry is { Name: "Items", CanExpandInline: true });
        await UiTestHost.WaitForAsync(() => list.ContainerFromItem(items) is { Bounds.Height: > 0 });
        Click(UiTestHost.FindRequiredDescendant<Button>((ListBoxItem)list.ContainerFromItem(items)!, "InspectorRootDisclosure"));
        await UiTestHost.WaitForAsync(() => Row("$.Items[0]") is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        Click(UiTestHost.FindRequiredDescendant<Button>(Row("$.Items[0]")!, "InspectorNestedDisclosure"));
        const string path = NestedInspectorEditIntegrationTests.PausedPath;
        await UiTestHost.WaitForAsync(() => runspace.FindInlineSheetRow(path) is { Node.CanEditNestedNote: true } &&
            Row(path) is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        Click(Row(path)!);
        Press(window, Key.Enter, PhysicalKey.Enter);
        DebuggerLocalValueWindow? editor = null;
        await UiTestHost.WaitForAsync(() => (editor = window.OwnedWindows.OfType<DebuggerLocalValueWindow>().SingleOrDefault())?
            .FindControl<TextBox>("VariableInput")?.IsFocused == true);
        var dialog = editor!;
        Assert.Contains("Paused local property", dialog.FindControl<TextBlock>("VariableContext")!.Text);
        Assert.Equal("7", dialog.FindControl<TextBox>("VariableInput")!.SelectedText);
        dialog.KeyTextInput("26");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "paused-inspector-set-value.png", shell.ContentRoot)));
        Raise(dialog, "ApplyLocalValueButton");
        try
        {
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.FindInlineSheetRow(path)?.Node.DisplayValue == "26" &&
                watch.DisplayValue == "26" && Row(path)?.IsFocused == true);
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException($"Dialog={dialog.IsVisible}; error={dialog.FindControl<TextBlock>("VariableError")?.Text}; " +
                $"row={runspace.FindInlineSheetRow(path)?.Node.DisplayValue}; watch={watch.DisplayValue}; " +
                $"focus={window.FocusManager?.GetFocusedElement()}; status={runspace.InspectionStatus}", error);
        }
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(frame, runspace.SelectedCallStackFrame);
        Assert.Same(target, runspace.InspectedTarget);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.True(runspace.FindInlineSheetRow(path)!.Node.CanEditNestedNote);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "paused-inspector-nested-value-refreshed.png", shell.ContentRoot)));

        await owner.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal(new object[] { 26, 0, 90 }, runspace.ResultRows.Skip(1));

        ListBoxItem? Row(string p) => runspace.FindInlineSheetRow(p) is { } item ? list.ContainerFromItem(item) as ListBoxItem : null;

        void Click(Control control)
        {
            var location = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(location, MouseButton.Left);
            window.MouseUp(location, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task ExpandedNestedValueAppliesWithoutRerunningAndRefreshesTheAliasedResult()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        window.Width = 1120;
        window.Height = 790;
        window.SetInspectorPaneWidth(305);
        owner.IsFileExplorerVisible = false;
        owner.SelectedDocument!.Text = await File.ReadAllTextAsync(
            Path.Combine(shell.ContentRoot, "scripts", "73-Nested-Inspector-Edit-Demo.ps1"), TestContext.Current.CancellationToken);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = NestedInspectorEditIntegrationTests.Source + "\n$psaNested\n" +
            "[pscustomobject]@{ Timeout = 7; Label = 'independent' }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 3 &&
            runspace.ResultRows.Count == 3);
        var root = Assert.IsType<PSObject>(runspace.ResultRows[0]);
        var nested = Assert.IsType<PSObject>(root.Properties["Direct"].Value);
        var independent = Assert.IsType<PSObject>(runspace.ResultRows[2]);
        Assert.Same(nested, runspace.ResultRows[1]);
        runspace.SelectedInspectorTarget = runspace.FindInspectorTarget(root);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        await UiTestHost.WaitForAsync(() => runspace.InspectionRequest is null &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Direct" && entry.CanExpandInline));
        var direct = runspace.InspectorEntries.Single(entry => entry.Name == "Direct");
        await UiTestHost.WaitForAsync(() => list.ContainerFromItem(direct) is { Bounds.Height: > 0 });
        Click(UiTestHost.FindRequiredDescendant<Button>((ListBoxItem)list.ContainerFromItem(direct)!, "InspectorRootDisclosure"));
        const string path = "$.Direct.Timeout";
        await UiTestHost.WaitForAsync(() => runspace.FindInlineSheetRow(path) is { Node.CanEditNestedNote: true } &&
            Row() is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        Assert.False(runspace.FindInlineSheetRow("$.Direct.Deferred")!.Node.CanEditNestedNote);
        var transcript = runspace.TranscriptBlocks.Count;

        Click(Row()!);
        Press(window, Key.Enter, PhysicalKey.Enter);
        var cancelled = await EditorAsync();
        cancelled.FindControl<TextBox>("VariableInput")!.Text = "8";
        Raise(cancelled, "CancelLocalValueButton");
        Assert.Equal(7, nested.Properties["Timeout"].Value);
        await UiTestHost.WaitForAsync(() => !cancelled.IsVisible && Row()?.IsFocused == true);

        var pencil = UiTestHost.FindRequiredDescendant<Button>(Row()!, "InspectorSetNestedValue");
        Assert.True(pencil.IsEffectivelyVisible);
        Click(pencil);
        var dialog = await EditorAsync();
        Assert.Equal("Set Property Value", dialog.Title);
        Assert.Equal(path, dialog.FindControl<TextBlock>("VariableName")!.Text);
        var input = dialog.FindControl<TextBox>("VariableInput")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        input.SelectAll();
        dialog.KeyTextInput("1 + 2");
        Assert.Equal("1 + 2", input.Text);
        Raise(dialog, "ApplyLocalValueButton");
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible || dialog.FindControl<TextBlock>("VariableError")!.IsVisible);
        Assert.True(dialog.IsVisible);
        Assert.Contains("literal", dialog.FindControl<TextBlock>("VariableError")!.Text);
        Assert.Equal(7, nested.Properties["Timeout"].Value);
        input.Text = "26";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "inspector-nested-set-value.png", shell.ContentRoot)));
        Raise(dialog, "ApplyLocalValueButton");
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.FindInlineSheetRow(path)?.Node.DisplayValue == "26" &&
            runspace.VisibleResultRows.Any(row => row.OutputIndex == 1 && row["Timeout"] == "26"));
        Assert.Equal(26, Assert.IsType<int>(nested.Properties["Timeout"].Value));
        Assert.Equal(7, Assert.IsType<int>(independent.Properties["Timeout"].Value));
        Assert.Equal("7", runspace.VisibleResultRows.Single(row => row.OutputIndex == 2)["Timeout"]);
        Assert.Equal(26d, runspace.VisibleResultRows.Single(row => row.OutputIndex == 1).GetCapturedChartNumber("Timeout"));
        Assert.Equal(transcript, runspace.TranscriptBlocks.Count);
        runspace.GroupedResultsTreeSource!.Expand(0);
        await UiTestHost.WaitForAsync(() => runspace.GroupedResultsTreeSource?.Rows.Count == 4);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-nested-edited-result.png", shell.ContentRoot)));

        runspace.CommandText = "$psaRoot.Direct.Timeout; $global:psaNestedGetterHits";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2 &&
            Equals(runspace.ResultRows[0], 26) && Equals(runspace.ResultRows[1], 0));

        ListBoxItem? Row() => runspace.FindInlineSheetRow(path) is { } item ? list.ContainerFromItem(item) as ListBoxItem : null;

        async Task<DebuggerLocalValueWindow> EditorAsync()
        {
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DebuggerLocalValueWindow>().Any(candidate => candidate.IsVisible));
            return Assert.Single(window.OwnedWindows.OfType<DebuggerLocalValueWindow>(), candidate => candidate.IsVisible);
        }

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }

    private static void Raise(Window window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Window target, Key key, PhysicalKey physical)
    {
        target.KeyPress(key, RawInputModifiers.None, physical, null);
        target.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
