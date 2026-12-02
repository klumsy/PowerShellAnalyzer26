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

public sealed class DebuggerLocalCollectionUiTests
{
    [AvaloniaFact]
    public async Task EditsStagedLocalsAndRefreshesWatchesWithoutMovingTheStop()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var token = TestContext.Current.CancellationToken;
        window.Width = 1280;
        window.Height = 900;
        window.SetInspectorPaneWidth(320);
        var runspace = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = runspace;
        var path = DebuggerLocalCollectionIntegrationTests.ScriptPath;
        await vm.OpenDocumentFromPathAsync(path, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path,
            DebuggerLocalCollectionIntegrationTests.StopLine, cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is { Index: 0 });
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var locals = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var filter = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
        var viewer = debugger.FindControl<Button>("ViewLocalValueButton")!;
        var flyout = Assert.IsType<Flyout>(viewer.Flyout);
        var stop = runspace.CurrentDebuggerStop;
        var active = runspace.SelectedCallStackFrame;
        var caret = vm.SelectedDocument!.CaretOffset;
        var transcript = runspace.ConsoleTranscript;

        runspace.WatchExpressionInput = "$samples[0]";
        await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        var watch = Assert.Single(runspace.WatchEntries);
        await UiTestHost.WaitForAsync(() => watch.DisplayValue == "12");

        await SelectLocalAsync("frozen");
        Click(viewer);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        Assert.False(EditButton().IsEffectivelyVisible);
        flyout.Hide();

        await SelectLocalAsync("samples");
        var discarded = await OpenEditorAsync();
        Assert.Equal("DEBUGGER LOCALS / COLLECTION", discarded.FindControl<TextBlock>("CollectionContextLabel")!.Text);
        Assert.Equal("$samples", discarded.FindControl<TextBlock>("CollectionPropertyName")!.Text);
        EditText(discarded, "CollectionValue", "55");
        Click(discarded.FindControl<Button>("CollectionCancel")!);
        await UiTestHost.WaitForAsync(() => !discarded.IsVisible);
        Assert.Equal("12", watch.DisplayValue);

        var edit = await OpenEditorAsync();
        Assert.Equal("12", edit.FindControl<TextBox>("CollectionValue")!.Text);
        EditText(edit, "CollectionValue", "46");
        await UiTestHost.CaptureAsync(edit, "debugger-edit-paused-collection.png", shell.ContentRoot);
        Click(edit.FindControl<Button>("CollectionApply")!);
        await UiTestHost.WaitForAsync(() => !edit.IsVisible && watch.DisplayValue == "46");
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(active, runspace.SelectedCallStackFrame);
        Assert.Equal("samples", runspace.SelectedDebuggerLocal?.Name);
        Assert.Equal(caret, vm.SelectedDocument.CaretOffset);
        Assert.Equal(transcript, runspace.ConsoleTranscript);

        await SelectLocalAsync("settings");
        var stale = await OpenEditorAsync();
        Assert.Equal("Mode", stale.FindControl<TextBox>("CollectionKey")!.Text);
        EditText(stale, "CollectionValue", "retired");
        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !stale.IsVisible);
        Assert.False(peer.IsDebuggerStopped);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        vm.SelectedRunspace = runspace;
        await SelectLocalAsync("settings");
        var dictionary = await OpenEditorAsync();
        Assert.Equal("draft", dictionary.FindControl<TextBox>("CollectionValue")!.Text);
        EditText(dictionary, "CollectionValue", "ready");
        await UiTestHost.CaptureAsync(dictionary, "debugger-edit-paused-map.png", shell.ContentRoot);
        Click(dictionary.FindControl<Button>("CollectionApply")!);
        await UiTestHost.WaitForAsync(() => !dictionary.IsVisible);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        await SelectLocalAsync("queue");
        var mixed = await OpenEditorAsync();
        Assert.Equal("VALUE / STRING", mixed.FindControl<TextBlock>("CollectionValueHeading")!.Text);
        Click(mixed.FindControl<Button>("CollectionMoveDown")!);
        Click(mixed.FindControl<Button>("CollectionAddItem")!);
        var valueType = mixed.FindControl<ComboBox>("CollectionNewValueType")!;
        Assert.True(valueType.IsEffectivelyVisible);
        valueType.SelectedItem = Assert.Single(valueType.Items.OfType<InspectorCollectionValueType>(), type => type.Name == "Int32");
        EditText(mixed, "CollectionValue", "19");
        await UiTestHost.CaptureAsync(mixed, "debugger-edit-mixed-locals.png", shell.ContentRoot);
        Click(mixed.FindControl<Button>("CollectionApply")!);
        await UiTestHost.WaitForAsync(() => !mixed.IsVisible);

        await vm.StartOrContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("OrderedDictionary:Mode,Level:ready,3"));
        Assert.Contains("Int32[]:46,17,21", runspace.ConsoleTranscript);
        Assert.Contains("Int32[]:12,17,21", runspace.ConsoleTranscript);
        Assert.Contains("OrderedDictionary:Mode,Level:draft,3", runspace.ConsoleTranscript);
        Assert.Contains("Object[]:7,review,True,19", runspace.ConsoleTranscript);
        Assert.Contains("Object[]:review,7,True", runspace.ConsoleTranscript);

        Button EditButton() => Assert.Single(((Control)flyout.Content!).GetVisualDescendants().OfType<Button>(),
            button => button.Name == "EditDebuggerLocalCollectionButton");

        async Task<InspectorCollectionEditorWindow> OpenEditorAsync()
        {
            Click(viewer);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && EditButton() is { Bounds.Height: > 0, IsEffectivelyVisible: true });
            Click(EditButton());
            InspectorCollectionEditorWindow? editor = null;
            await UiTestHost.WaitForAsync(() =>
                (editor = window.OwnedWindows.OfType<InspectorCollectionEditorWindow>().SingleOrDefault())?
                    .FindControl<ListBox>("CollectionSlots")?.ContainerFromIndex(0) is { Bounds.Height: > 0 });
            return editor!;
        }

        async Task SelectLocalAsync(string name)
        {
            filter.Text = name;
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() =>
                (row = locals.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.DataContext is DebuggerVariableViewModel local && local.Name == name))
                    is { Bounds.Height: > 0 });
            Click(row!);
            await UiTestHost.WaitForAsync(() => runspace.SelectedDebuggerLocal?.Name == name);
        }
    }

    private static void EditText(Window dialog, string name, string value)
    {
        var editor = dialog.FindControl<TextBox>(name)!;
        Click(editor);
        editor.SelectAll();
        dialog.KeyTextInput(value);
        Assert.Equal(value, editor.Text);
    }

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(position, MouseButton.Left);
        root.MouseUp(position, MouseButton.Left);
    }
}
