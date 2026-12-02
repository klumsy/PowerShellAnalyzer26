using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkbenchInspectorModeUiTests
{
    [AvaloniaFact]
    public async Task FirstStopRevealsDebuggerAndManualSelectionStaysWithItsRunspace()
    {
        using var fixture = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(fixture.CallerPath, "$reading = 40\n$reading += 2\n'Reading ready'\n", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1120;
        window.Height = 780;
        window.SetInspectorPaneWidth(284);
        var first = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(fixture.CallerPath, token);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var propertiesMode = window.FindControl<ToggleButton>("InspectorPropertiesModeButton")!;
        var debuggerMode = window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!;
        Assert.True(editorView.FocusEditor());
        Assert.False(debugger.IsEffectivelyVisible);

        Press(Key.F11, PhysicalKey.F11);
        await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped && vm.SelectedDocument?.CurrentExecutionLine == 1 && debugger.IsEffectivelyVisible);
        Assert.True(editor.TextArea.IsKeyboardFocusWithin);
        Press(Key.F10, PhysicalKey.F10);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.CurrentExecutionLine == 2 && first.DebuggerLocals.Any(row => row.Name == "reading"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "runspace-debugger-first-stop.png", shell.ContentRoot)));

        propertiesMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(debugger.IsEffectivelyVisible);
        Press(Key.F10, PhysicalKey.F10);
        await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped && vm.SelectedDocument?.CurrentExecutionLine == 3);
        Assert.False(debugger.IsEffectivelyVisible);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        Assert.NotSame(first, second);
        Assert.False(debugger.IsEffectivelyVisible);
        debuggerMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(debugger.IsEffectivelyVisible);
        vm.SelectedRunspace = first;
        Assert.False(debugger.IsEffectivelyVisible);
        Assert.True(first.IsDebuggerStopped);
        Press(Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => !first.IsBusy);
        Assert.False(debugger.IsEffectivelyVisible);
        vm.SelectedRunspace = second;
        Assert.True(debugger.IsEffectivelyVisible);
        vm.SelectedRunspace = first;
        Assert.False(debugger.IsEffectivelyVisible);

        Press(Key.F11, PhysicalKey.F11);
        await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped && debugger.IsEffectivelyVisible);
        Press(Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && !debugger.IsEffectivelyVisible);

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task BackgroundStopDoesNotChangeTheActiveRunspaceOrOpenACollapsedInspector()
    {
        using var fixture = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var gate = Path.Combine(fixture.Root, "debug-release.txt");
        await File.WriteAllTextAsync(fixture.CallerPath,
            $"while (-not [IO.File]::Exists('{gate.Replace("'", "''", StringComparison.Ordinal)}')) {{ Start-Sleep -Milliseconds 20 }}\n'Paused safely'\n", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var first = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(fixture.CallerPath, token);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        vm.SelectedRunspace = first;
        Assert.NotNull(await first.Session.ToggleLineBreakpointAsync(fixture.CallerPath, 2, cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => first.IsBusy);
        vm.SelectedRunspace = second;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        await File.WriteAllTextAsync(gate, "ready", token);
        await UiTestHost.WaitForAsync(() => first.IsDebuggerStopped);
        Assert.Same(second, vm.SelectedRunspace);
        Assert.True(command.IsFocused);
        Assert.False(debugger.IsEffectivelyVisible);

        vm.IsPropertyPaneVisible = false;
        vm.SelectedRunspace = first;
        Assert.False(debugger.IsEffectivelyVisible);
        Assert.False(vm.IsPropertyPaneVisible);
        vm.IsPropertyPaneVisible = true;
        await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && !debugger.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task OutputDockStaysInPlaceAndHidingItsDebuggerDoesNotGetUndoneByTheNextStep()
    {
        using var fixture = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(fixture.CallerPath, "$reading = 40\n$reading += 2\n$reading\n", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(fixture.CallerPath, token);
        runspace.IsPropertiesDockedInOutput = true;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var propertiesHost = workspace.FindControl<Grid>("OutputPropertiesHost")!;
        Assert.IsType<InspectorToolView>(Assert.Single(propertiesHost.Children));
        Assert.False(debugger.IsEffectivelyVisible);

        await vm.StepIntoCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && debugger.IsEffectivelyVisible);
        Assert.IsType<InspectorToolView>(Assert.Single(propertiesHost.Children));
        window.FindControl<Button>("HideDockedDebuggerPaneButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(debugger.IsEffectivelyVisible);
        await vm.StepOverCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && vm.SelectedDocument?.CurrentExecutionLine == 2);
        Assert.False(debugger.IsEffectivelyVisible);
        Assert.True(runspace.IsPropertiesDockedInOutput);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !debugger.IsEffectivelyVisible);
    }
}
