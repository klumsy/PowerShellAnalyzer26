using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class TypedBreakpointUiTests
{
    [AvaloniaFact]
    public async Task ManagerCreatesAndControlsNativeBreakpointKindsPerRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.SetInspectorPaneWidth(360);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var scriptsFolder = Path.Combine(shell.ContentRoot, "scripts");
        await vm.OpenFolderAsync(scriptsFolder);
        var path = Path.Combine(scriptsFolder, "96-Breakpoints-Demo.ps1");
        await vm.OpenDocumentFromPathAsync(path);
        var document = vm.SelectedDocument!;
        document.CaretLine = 13;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        var sourceLine = Assert.Single(runspace.Breakpoints);
        Assert.Null(await vm.ApplyBreakpointConditionAsync(runspace, sourceLine, "$null -eq $error[0]"));

        shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var input = manager.FindControl<TextBox>("BreakpointTargetInput")!;
        var add = manager.FindControl<Button>("AddBreakpointButton")!;
        var kind = manager.FindControl<ComboBox>("BreakpointKindPicker")!;
        var access = manager.FindControl<ComboBox>("VariableAccessPicker")!;
        var error = manager.FindControl<TextBlock>("AddBreakpointError")!;
        Invoke(add);
        await UiTestHost.WaitForAsync(() => error.IsVisible && error.Text == "Enter a command name.");

        Assert.False(access.IsVisible);
        Assert.True(input.Focus());
        manager.KeyTextInput("Invoke-CollectReading");
        manager.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 2 && !error.IsVisible);
        var command = Assert.Single(runspace.Breakpoints, item => item.Kind == BreakpointKind.Command);
        Assert.Equal(("Invoke-CollectReading", "Runspace-wide"), (command.Trigger, command.ScopeLabel));

        kind.SelectedIndex = 1;
        await UiTestHost.WaitForAsync(() => access.IsVisible);
        access.SelectedIndex = 0;
        var scope = manager.FindControl<CheckBox>("CurrentScriptOnlyBox")!;
        scope.IsChecked = true;
        Assert.True(input.Focus());
        manager.KeyTextInput("$reading");
        Invoke(add);
        await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 3 && !error.IsVisible);
        var variable = Assert.Single(runspace.Breakpoints, item => item.Kind == BreakpointKind.Variable);
        Assert.Equal(("$reading", "Variable · Write", path), (variable.Trigger, variable.KindLabel, variable.Path));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.SelectedItem, variable));
        var conditionButton = manager.FindControl<Button>("EditBreakpointConditionButton")!;
        Assert.True(conditionButton.IsEnabled);
        Invoke(conditionButton);
        await UiTestHost.WaitForAsync(() => manager.OwnedWindows.OfType<BreakpointConditionWindow>().Any());
        var editor = Assert.Single(manager.OwnedWindows.OfType<BreakpointConditionWindow>());
        var inputCondition = editor.FindControl<TextBox>("ConditionInput")!;
        await UiTestHost.WaitForAsync(() => inputCondition.IsFocused);
        var label = editor.FindControl<TextBlock>("ConditionLocation")!;
        Assert.Contains("$reading / 96-Breakpoints-Demo.ps1", label.Text, StringComparison.Ordinal);
        const string expression = "$reading.Sample -eq 42";
        editor.KeyTextInput(expression);
        editor.FindControl<ComboBox>("HitModePicker")!.SelectedIndex = 1;
        editor.FindControl<TextBox>("HitCountInput")!.Text = "1";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(editor, "debugger-variable-stop-rules.png", shell.ContentRoot)));
        Invoke(editor.FindControl<Button>("ApplyConditionButton")!);
        var filter = new BreakpointHitFilter(BreakpointHitMode.Exactly, 1);
        await UiTestHost.WaitForAsync(() => !editor.IsVisible && variable.Condition == expression && variable.HitFilter == filter);
        Assert.Same(variable, grid.SelectedItem);
        Assert.False(manager.FindControl<Button>("EditTracepointButton")!.IsEnabled);
        Assert.Equal([13], document.BreakpointLines.ToArray());

        var toggle = manager.FindControl<Button>("ToggleBreakpointEnabledButton")!;
        Invoke(toggle);
        await UiTestHost.WaitForAsync(() => !variable.Enabled);
        Invoke(toggle);
        await UiTestHost.WaitForAsync(() => variable.Enabled);
        Assert.Equal([13], document.BreakpointLines.ToArray());

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var secondRunspace = vm.SelectedRunspace!;
        Assert.NotSame(runspace, secondRunspace);
        Assert.Empty(secondRunspace.Breakpoints);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.ItemsSource, secondRunspace.Breakpoints));
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.ItemsSource, runspace.Breakpoints));

        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.DebuggerStopReason == "Command breakpoint: Invoke-CollectReading");
        Assert.Equal(1, command.HitCount);
        grid.SelectedItem = command;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "debugger-typed-breakpoint-manager.png", shell.ContentRoot)));
        manager.Close();

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.DebuggerStopReason == "Variable breakpoint (Write): $reading");
        Assert.Equal(1, variable.HitCount);
        Assert.Equal(filter, Assert.Single(runspace.CurrentDebuggerStop!.Breakpoints).HitFilter);
        shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && debugger.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block.IsEffectivelyVisible && block.Text == runspace.DebuggerStopReason));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-variable-breakpoint-stop.png", shell.ContentRoot)));

        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && string.IsNullOrEmpty(runspace.DebuggerStopReason));
        await vm.RemoveBreakpointCommand.ExecuteAsync(variable);
        Assert.DoesNotContain(variable, runspace.Breakpoints);
        Assert.Equal([13], document.BreakpointLines.ToArray());

        static void Invoke(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled);
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        }
    }
}
