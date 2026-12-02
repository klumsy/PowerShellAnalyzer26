using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class RunspaceStartupProfileUiTests
{
    [AvaloniaFact]
    public async Task SaveValidatesSourceAndNewAndResetRunspacesApplyTheLatestOptIn()
    {
        var profile = Directory.CreateTempSubdirectory("psa-startup-profile-ui-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            var vm = shell.ViewModel;
            var existing = Assert.Single(vm.Runspaces);
            await UiTestHost.WaitForAsync(() => existing.CurrentPromptText == "PSA26>");
            var dialog = await OpenProfileAsync(shell.Window);
            var script = dialog.FindControl<TextEditor>("ProfileEditor")!;
            var enabled = dialog.FindControl<CheckBox>("ProfileEnabled")!;
            Assert.False(enabled.IsChecked);
            Assert.Contains("function Prompt", script.Text, StringComparison.Ordinal);
            enabled.IsChecked = true;
            script.Text = "function Prompt {";
            await ClickAsync(dialog, "SaveProfileButton");
            await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("ProfileStatus")!.Text?.Contains("Line 1", StringComparison.Ordinal) == true);
            Assert.False(File.Exists(Path.Combine(profile.FullName, "Runspaces", "startup-profile.json")));
            script.Text = """
                function Prompt { 'RELAY>' }
                $startSignal = 47
                'Relay profile loaded'
                """;
            dialog.Width = dialog.MinWidth;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "runspace-profile-editor.png", shell.ContentRoot)));
            await ClickAsync(dialog, "SaveProfileButton");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
            Assert.Equal("PSA26>", existing.CurrentPromptText);
            await AssertResultAsync(vm, "Test-Path variable:startSignal", false);

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var fresh = vm.SelectedRunspace!;
            await UiTestHost.WaitForAsync(() => !fresh.IsStartingProfile && !fresh.IsBusy && fresh.CurrentPromptText == "RELAY>");
            Assert.Contains("Relay profile loaded", fresh.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Contains(fresh.TranscriptBlocks, block => block.CommandText == "Runspace startup profile");
            Assert.DoesNotContain("$startSignal = 47", fresh.ConsoleTranscript, StringComparison.Ordinal);
            Assert.False(fresh.TryMoveHistory(-1));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "runspace-profile-ready.png", shell.ContentRoot)));
            await AssertResultAsync(vm, "@(Get-History).Count", 0);
            await AssertResultAsync(vm, "$startSignal", 47);

            var change = await OpenProfileAsync(shell.Window);
            change.FindControl<TextEditor>("ProfileEditor")!.Text = "function Prompt { 'DISPATCH>' }; $startSignal = 51";
            await ClickAsync(change, "SaveProfileButton");
            await UiTestHost.WaitForAsync(() => !change.IsVisible);
            var rebuilt = await ResetAsync(shell.Window, vm, "DISPATCH>");
            Assert.Equal(fresh.Name, rebuilt.Name);
            await AssertResultAsync(vm, "$startSignal", 51);

            var disable = await OpenProfileAsync(shell.Window);
            Assert.True(disable.FindControl<CheckBox>("ProfileEnabled")!.IsChecked);
            disable.FindControl<CheckBox>("ProfileEnabled")!.IsChecked = false;
            await ClickAsync(disable, "SaveProfileButton");
            await UiTestHost.WaitForAsync(() => !disable.IsVisible);
            Assert.Equal("DISPATCH>", rebuilt.CurrentPromptText);
            var reset = await ResetAsync(shell.Window, vm, "PSA26>");
            Assert.Equal(rebuilt.Name, reset.Name);
            await AssertResultAsync(vm, "Test-Path variable:startSignal", false);
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task StartupCanBeStoppedAtAHostPromptWithoutSubmittingTheUsersDraft()
    {
        var profile = Directory.CreateTempSubdirectory("psa-startup-stop-ui-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            await new JsonRunspaceProfileStore().SaveAsync(profile.FullName, new(Guid.Empty, true, """
                $started = 42
                $null = Read-Host 'Startup input'
                $afterProfileInput = 'not reached'
                """), token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            await UiTestHost.WaitForAsync(() => runspace.IsBusy && runspace.IsStartingProfile && runspace.PendingHostPrompt is not null);
            runspace.CommandText = "$started";
            Assert.False(vm.RunCommandCommand.CanExecute(null));
            Assert.False(vm.RunDocumentCommand.CanExecute(null));
            await vm.RunCommandCommand.ExecuteAsync(null);
            Assert.Equal("$started", runspace.CommandText);
            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsStartingProfile && runspace.PendingHostPrompt is null);
            Assert.Contains("startup profile stopped", runspace.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("$started", runspace.CommandText);
            Assert.False(runspace.TryMoveHistory(-1));
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains(42));
            await AssertResultAsync(vm, "Test-Path variable:afterProfileInput", false);
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedProfileLeavesAnAvailableSession(bool corrupt)
    {
        var profile = Directory.CreateTempSubdirectory("psa-startup-errors-ui-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            if (corrupt)
            {
                var dir = Directory.CreateDirectory(Path.Combine(profile.FullName, "Runspaces"));
                await File.WriteAllTextAsync(Path.Combine(dir.FullName, "startup-profile.json"), "wrong format", token);
            }
            else
                await new JsonRunspaceProfileStore().SaveAsync(profile.FullName,
                    new(Guid.Empty, true, "throw 'startup failed deliberately'"), token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsStartingProfile && runspace.CurrentPromptText == "PSA26>" &&
                runspace.ConsoleTranscript.Contains(corrupt ? "startup profile skipped" : "startup failed deliberately", StringComparison.OrdinalIgnoreCase));
            runspace.CommandText = "'interactive remains available'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("interactive remains available"));
        }
        finally { profile.Delete(recursive: true); }
    }

    private static async Task AssertResultAsync(MainWindowViewModel workspace, string command, object expected)
    {
        var tab = workspace.SelectedRunspace!;
        tab.CommandText = command;
        await workspace.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !tab.IsBusy && tab.ResultRows.Contains(expected));
    }

    private static async Task<RunspaceTabViewModel> ResetAsync(Window window, MainWindowViewModel workspace, string expectedPrompt)
    {
        var before = workspace.SelectedRunspace;
        window.FindControl<MenuItem>("ResetRunspaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RunspaceActionWindow>().Any());
        await ClickAsync(Assert.Single(window.OwnedWindows.OfType<RunspaceActionWindow>()), "ConfirmRunspaceActionButton");
        await UiTestHost.WaitForAsync(() => workspace.SelectedRunspace is { IsBusy: false, IsStartingProfile: false } tab &&
            tab.CurrentPromptText == expectedPrompt && !ReferenceEquals(tab, before));
        return workspace.SelectedRunspace!;
    }

    private static async Task<RunspaceProfileWindow> OpenProfileAsync(Window window)
    {
        window.FindControl<MenuItem>("RunspaceStartupProfileMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RunspaceProfileWindow>().Any());
        var profile = Assert.Single(window.OwnedWindows.OfType<RunspaceProfileWindow>());
        await UiTestHost.WaitForAsync(() => profile.FindControl<Button>("SaveProfileButton")!.IsEffectivelyEnabled);
        return profile;
    }

    private static async Task ClickAsync(Window window, string buttonName)
    {
        var button = window.FindControl<Button>(buttonName)!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var center = button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        if (window.IsVisible) window.MouseUp(center, MouseButton.Left);
    }
}
