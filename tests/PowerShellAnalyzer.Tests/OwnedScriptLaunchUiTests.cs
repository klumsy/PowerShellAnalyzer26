using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptLaunchUiTests
{
    [AvaloniaFact]
    public async Task ReviewSavedProfileAndRestartAnExactPrivateInvocationWithoutChangingWorkbenchState()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-private-configured-ui-");
        try
        {
            var folder = root.CreateSubdirectory("Ridge [staging]").FullName;
            var path = Path.Combine(root.FullName, "Debug-RidgeSurvey.ps1");
            const string source = """
                param([int]$Interval, [Parameter(Mandatory)][string]$Station, [switch]$DryRun)
                $report = "$Station / $Interval minutes / dry run: $($DryRun.IsPresent)"
                $report
                (Get-Location).ProviderPath
                """;
            await File.WriteAllTextAsync(path, source, token);
            var store = new JsonScriptLaunchProfileStore();
            const string profileName = "Ridge dry run";
            Assert.True(ScriptLaunchOptions.TryParse(folder, """{"Station":"North Ridge","DryRun":true}""", "[15]",
                out var settings, out var error), error);
            var saved = await store.SaveAsync(root.FullName, path, ScriptLaunchProfileSet.Empty with
            {
                Profiles = [new(profileName, settings)]
            }, token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName);
            var owner = shell.ViewModel;
            var main = shell.Window;
            var runspace = Assert.Single(owner.Runspaces);
            await owner.OpenDocumentFromPathAsync(path, token);
            await UiTestHost.WaitForAsync(() => !string.IsNullOrEmpty(runspace.CurrentLocationPath));
            runspace.CommandText = "unfinished workbench command";
            var location = runspace.CurrentLocationPath;
            var transcript = runspace.ConsoleTranscript;
            var execution = runspace.LatestExecutionRequestId;
            main.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var window = Assert.Single(main.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await UiTestHost.WaitForAsync(() => window.ClientSize.Width == window.MinWidth);
            var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
            Click(window, "OwnedDebugLaunchSettings");
            var dialog = Assert.Single(window.OwnedWindows.OfType<ScriptLaunchWindow>());
            var profiles = dialog.FindControl<ComboBox>("LaunchProfilesList")!;
            await UiTestHost.WaitForAsync(() => profiles.Items.Count == 1);
            Assert.True(string.IsNullOrEmpty(dialog.FindControl<TextBox>("LaunchNamed")!.Text));
            profiles.SelectedItem = profileName;
            Click(dialog, "LoadLaunchProfileButton");
            Assert.Equal(folder, dialog.FindControl<TextBox>("LaunchDirectory")!.Text);
            Assert.Equal("[15]", dialog.FindControl<TextBox>("LaunchPositional")!.Text);
            Assert.False(dialog.FindControl<Button>("LaunchRunButton")!.IsVisible);
            await UiTestHost.CaptureAsync(dialog, "owned-debugger-launch-profile.png", shell.ContentRoot);
            Click(dialog, "LaunchDebugButton");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && debugger.LaunchSettingsSummary == "2 named / 1 positional / folder set");
            Assert.True(debugger.CanLaunch);
            Assert.Null(debugger.StopId);
            Assert.Equal(execution, runspace.LatestExecutionRequestId);
            await UiTestHost.CaptureAsync(window, "owned-debugger-launch-ready.png", shell.ContentRoot);

            var moved = folder + " moved";
            Directory.Move(folder, moved);
            Click(window, "OwnedDebugLaunch");
            await UiTestHost.WaitForAsync(() => debugger.Status == "Working directory unavailable" && debugger.CanLaunch);
            Assert.Null(debugger.StopId);
            Assert.DoesNotContain("North Ridge", debugger.Output, StringComparison.Ordinal);
            Directory.Move(moved, folder);

            Click(window, "OwnedDebugLaunch");
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.CanRestart);
            var first = Assert.IsType<OwnedScriptDebuggerViewModel.Frame>(debugger.SelectedFrame);
            Assert.Equal(path, first.SourcePath);
            Assert.Null(debugger.PendingHostPrompt);

            Directory.Move(folder, moved);
            Click(window, "OwnedDebugRestart");
            await UiTestHost.WaitForAsync(() => debugger.Notice.Contains("no longer available", StringComparison.Ordinal));
            Assert.Same(first, debugger.SelectedFrame);
            Assert.True(debugger.CanResume);
            Directory.Move(moved, folder);

            Assert.True(ScriptLaunchOptions.TryParse(folder, """{"Station":"Changed profile","DryRun":false}""", "[60]",
                out var revised, out error), error);
            await store.SaveAsync(root.FullName, path, saved with { Profiles = [new(profileName, revised)] }, token);
            Click(window, "OwnedDebugRestart");
            await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame is { } frame && !ReferenceEquals(frame, first));
            Assert.Equal(path, debugger.SelectedFrame!.SourcePath);
            Click(window, "OwnedDebugContinue");
            await UiTestHost.WaitForAsync(() => debugger.StopId is null && debugger.Output.Contains(folder, StringComparison.Ordinal));
            Assert.Contains("North Ridge / 15 minutes / dry run: True", debugger.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Changed profile", debugger.Output, StringComparison.Ordinal);
            Assert.Equal("unfinished workbench command", runspace.CommandText);
            Assert.Equal(location, runspace.CurrentLocationPath);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            Assert.Equal(execution, runspace.LatestExecutionRequestId);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task AChangedSourceRetiresAnOpenPrivateSettingsDialog()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-private-stale-settings-");
        try
        {
            var path = Path.Combine(root.FullName, "Inspect-Relay.ps1");
            await File.WriteAllTextAsync(path, "'saved version'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName);
            var main = shell.Window;
            var owner = shell.ViewModel;
            await owner.OpenDocumentFromPathAsync(path, token);
            var document = owner.SelectedDocument!;
            main.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var window = Assert.Single(main.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
            var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);

            Click(window, "OwnedDebugLaunchSettings");
            var dialog = Assert.Single(window.OwnedWindows.OfType<ScriptLaunchWindow>());
            dialog.FindControl<TextBox>("LaunchNamed")!.Text = """{"Name":"stale review"}""";
            document.Text = "'unsaved newer version'";
            Click(dialog, "LaunchDebugButton");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
            Assert.Null(debugger.PendingLaunchSettings);
            Assert.Null(debugger.StopId);
            Click(window, "OwnedDebugLaunch");
            await UiTestHost.WaitForAsync(() => debugger.Status == "Script changed");
            Assert.Empty(debugger.Output);
            Assert.Equal("'saved version'", await File.ReadAllTextAsync(path, token));
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Click(Window window, string name)
    {
        var control = window.FindControl<Button>(name)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
