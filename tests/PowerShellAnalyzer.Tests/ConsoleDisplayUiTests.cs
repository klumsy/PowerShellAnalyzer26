using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ConsoleDisplayUiTests
{
    [AvaloniaFact]
    public async Task FixedWidthAndFontAreIndependentPerRunspaceAndHistoryStaysExact()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1240;
        window.Height = 760;
        var original = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = original;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        original.CommandText = "# Leave this draft intact";
        var settings = await OpenAsync(shell);
        settings.FindControl<ComboBox>("ConsoleWidthModePicker")!.SelectedIndex = (int)ConsoleWidthMode.Fixed;
        settings.FindControl<NumericUpDown>("FixedConsoleColumns")!.Value = 50;
        settings.FindControl<NumericUpDown>("ConsoleDisplayFontSize")!.Value = 16;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(settings, "console-display-settings.png", shell.ContentRoot)));
        await ApplyAsync(settings);
        await UiTestHost.WaitForAsync(() => !settings.IsVisible && command.IsFocused && command.FontSize == 16);
        Assert.True(command.Bounds.Height > 24);
        Assert.Equal("# Leave this draft intact", original.CommandText);
        Assert.Null(peer.ConsoleColumnsForExecution);
        Assert.DoesNotContain(original.TranscriptBlocks, block => block.HasCommandText);

        await RunAsync(vm, original, ConsoleDisplayIntegrationTests.Sample);
        var captured = original.ConsoleTranscript;
        Assert.DoesNotContain("sensor assemblies.", captured, StringComparison.Ordinal);
        var visual = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(block =>
            block.Name == "TranscriptOutputText" && block.IsEffectivelyVisible && block.Text?.Contains("North Pier", StringComparison.Ordinal) == true);
        Assert.Equal(16, visual.FontSize);

        vm.SelectedRunspace = peer;
        await RunAsync(vm, peer, ConsoleDisplayIntegrationTests.Sample);
        Assert.Contains("sensor assemblies.", peer.ConsoleTranscript, StringComparison.Ordinal);
        Assert.Equal(11.5, command.FontSize);
        vm.SelectedRunspace = original;
        await UiTestHost.WaitForAsync(() => command.FontSize == 16);
        Assert.Equal(50, original.ConsoleColumnsForExecution);
        Assert.Equal(captured, original.ConsoleTranscript);
    }

    [AvaloniaFact]
    public async Task FitUsesTheCurrentPaneButOnlyChangesWidthForTheNextCommand()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var owner = vm.SelectedRunspace!;
        window.Width = 1100;
        var settings = await OpenAsync(shell);
        settings.FindControl<ComboBox>("ConsoleWidthModePicker")!.SelectedIndex = (int)ConsoleWidthMode.Fit;
        settings.FindControl<NumericUpDown>("ConsoleDisplayFontSize")!.Value = 14;
        await ApplyAsync(settings);
        await UiTestHost.WaitForAsync(() => !settings.IsVisible && owner.ConsoleColumnsForExecution > ConsoleOutputWidth.Minimum);
        var original = owner.ConsoleColumnsForExecution!.Value;

        owner.CommandText = """
            $columns = $Host.UI.RawUI.BufferSize.Width
            $null = Read-Host 'Resize the pane'
            "$columns/$($Host.UI.RawUI.BufferSize.Width)"
            """;
        var run = vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => owner.PendingHostPrompt is not null);
        window.Width = 1490;
        await UiTestHost.WaitForAsync(() => owner.ConsoleColumnsForExecution > original);
        var fitted = owner.ConsoleColumnsForExecution!.Value;
        Assert.True(owner.Session.TryReplyToHostPrompt(owner.PendingHostPrompt!.Id, new HostPromptResponse.Line("ready")));
        await run;
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.Contains($"{original}/{original}"));

        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await RunAsync(vm, owner, ConsoleDisplayIntegrationTests.Geometry);
        Assert.Contains($"$width={fitted}/{fitted}", owner.ResultRows);
    }

    [AvaloniaFact]
    public async Task AnOpenDialogCannotChangeTheSettingsOfASwitchedRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var prior = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        vm.SelectedRunspace = prior;
        var settings = await OpenAsync(shell);
        settings.FindControl<NumericUpDown>("ConsoleDisplayFontSize")!.Value = 20;
        vm.SelectedRunspace = other;
        await ApplyAsync(settings);
        await UiTestHost.WaitForAsync(() => !settings.IsVisible);
        Assert.Same(ConsoleDisplay.Default, prior.ConsoleDisplaySettings);
        Assert.Same(ConsoleDisplay.Default, other.ConsoleDisplaySettings);
    }

    private static async Task RunAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string script)
    {
        runspace.CommandText = script;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LastExecutionScriptText == script);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
    }

    private static async Task<ConsoleDisplayWindow> OpenAsync(UiShellHandle shell)
    {
        shell.Window.FindControl<MenuItem>("ConsoleDisplayMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<ConsoleDisplayWindow>().Any(dialog => dialog.IsVisible));
        return Assert.Single(shell.Window.OwnedWindows.OfType<ConsoleDisplayWindow>());
    }

    private static async Task ApplyAsync(ConsoleDisplayWindow window)
    {
        var button = window.FindControl<Button>("ApplyConsoleDisplay")!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
