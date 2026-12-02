using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptLaunchUiTests
{
    [AvaloniaFact]
    public async Task RunMenuValidatesArgumentsAndRemembersSettingsWithoutSubmittingTheConsoleDraft()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-launch-run-ui-");
        try
        {
            var path = Path.Combine(root.FullName, "Run-Survey.ps1");
            const string source = """
                param([string]$Name, [int]$Interval)
                "$Name every $Interval minutes"
                """;
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName);
            var vm = shell.ViewModel;
            var session = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(path, token);
            session.CommandText = "unfinished command";
            var window = Open(shell.Window, "RunWithArgumentsMenuItem");
            var named = window.FindControl<TextBox>("LaunchNamed")!;
            named.Text = """{"Name":"drop-in survey","name":"duplicate"}""";
            Click(window, "LaunchRunButton");
            Assert.True(window.IsVisible);
            Assert.False(session.IsBusy);
            Assert.Contains("unique", window.FindControl<TextBlock>("LaunchFeedback")!.Text, StringComparison.Ordinal);

            named.Text = """{"Name":"North Ridge"}""";
            window.FindControl<TextBox>("LaunchPositional")!.Text = "[15]";
            var request = session.LatestExecutionRequestId;
            Click(window, "LaunchRunButton");
            await UiTestHost.WaitForAsync(() => !window.IsVisible && !session.IsBusy && session.LatestExecutionRequestId > request &&
                session.ConsoleTranscript.Contains("North Ridge every 15 minutes", StringComparison.Ordinal));
            Assert.Equal("unfinished command", session.CommandText);
            Assert.False(session.TryMoveHistory(-1));
            Assert.DoesNotContain(session.TranscriptBlocks, block => block.CommandText.Contains("North Ridge", StringComparison.Ordinal));

            var reopened = Open(shell.Window, "RunWithArgumentsMenuItem");
            Assert.Equal("""{"Name":"North Ridge"}""", reopened.FindControl<TextBox>("LaunchNamed")!.Text);
            Assert.Equal("[15]", reopened.FindControl<TextBox>("LaunchPositional")!.Text);
            await UiTestHost.WaitForAsync(() => reopened.IsVisible);
            reopened.Close();
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task DebugAndRestartKeepTheExactLaunchArgumentsAndLocation()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-launch-debug-ui-");
        try
        {
            var working = root.CreateSubdirectory("North Ridge [staging]").FullName;
            var path = Path.Combine(root.FullName, "Debug-Survey.ps1");
            const string script = """
                param([string]$Station, [int]$Interval, [switch]$DryRun)
                $summary = "$Station / $Interval minutes / dry run: $($DryRun.IsPresent)"
                $summary
                (Get-Location).ProviderPath
                """;
            await File.WriteAllTextAsync(path, script, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(path, token);
            await runspace.Session.AddLineBreakpointAsync(path, 3, cancellationToken: token);
            runspace.CommandText = "unfinished debug command";

            var dialog = Open(shell.Window, "DebugWithArgumentsMenuItem");
            dialog.FindControl<TextBox>("LaunchDirectory")!.Text = working;
            dialog.FindControl<TextBox>("LaunchNamed")!.Text = """{"Station":"North Ridge","DryRun":true}""";
            dialog.FindControl<TextBox>("LaunchPositional")!.Text = "[15]";
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "script-launch-settings.png", shell.ContentRoot)));
            Click(dialog, "LaunchDebugButton");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.IsDebuggerStopped &&
                vm.RestartDebugCommand.CanExecute(null));
            var first = runspace.CurrentDebuggerStop!;
            Assert.Equal((path, 3), (first.ScriptPath, first.Line));

            var movedWorking = working + " moved";
            Directory.Move(working, movedWorking);
            await vm.RestartDebugCommand.ExecuteAsync(null);
            Assert.Equal(first.StopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.Contains("working directory is no longer available", vm.StatusText, StringComparison.Ordinal);
            Directory.Move(movedWorking, working);

            await vm.RestartDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.StopId > first.StopId);
            Assert.Equal((path, 3), (runspace.CurrentDebuggerStop?.ScriptPath, runspace.CurrentDebuggerStop?.Line));
            await vm.StartOrContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains(working, StringComparison.Ordinal));
            Assert.Contains("North Ridge / 15 minutes / dry run: True", runspace.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Equal("unfinished debug command", runspace.CommandText);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task NamedProfilesAreExplicitlySavedAndReusedAfterReopeningTheWorkbench()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-launch-profiles-ui-");
        try
        {
            var path = Path.Combine(root.FullName, "Invoke-RidgeSurvey.ps1");
            var otherPath = Path.Combine(root.FullName, "Invoke-HarborSurvey.ps1");
            var working = root.CreateSubdirectory("Ridge [staging]").FullName;
            const string script = """
                param([string]$Station, [int]$Interval, [switch]$DryRun)
                $report = "$Station every $Interval minutes; dry run: $($DryRun.IsPresent)"
                $report
                (Get-Location).ProviderPath
                """;
            await File.WriteAllTextAsync(path, script, token);
            await File.WriteAllTextAsync(otherPath, script, token);
            const string preview = "Ridge dry run";
            const string regular = "Harbor survey";
            const string args = """{"Station":"North Ridge","DryRun":true}""";
            await using (var first = await UiTestHost.LaunchMainWindowAsync(root.FullName))
            {
                var runspace = Assert.Single(first.ViewModel.Runspaces);
                await first.ViewModel.OpenDocumentFromPathAsync(path, token);
                var request = runspace.LatestExecutionRequestId;
                var dialog = Open(first.Window, "RunWithArgumentsMenuItem");
                await UiTestHost.WaitForAsync(() => ProfileStatus(dialog).StartsWith("Name and save", StringComparison.Ordinal));
                Box(dialog, "LaunchProfileName").Text = preview;
                Box(dialog, "LaunchDirectory").Text = working;
                Box(dialog, "LaunchNamed").Text = args;
                Box(dialog, "LaunchPositional").Text = "[15]";
                Assert.True(Box(dialog, "LaunchProfileName").Focus());
                dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await UiTestHost.WaitForAsync(() => ProfileStatus(dialog).StartsWith("Saved Ridge", StringComparison.Ordinal));

                Box(dialog, "LaunchProfileName").Text = regular;
                Box(dialog, "LaunchNamed").Text = """{"Station":"Harbor","DryRun":false}""";
                Box(dialog, "LaunchPositional").Text = "[30]";
                Click(dialog, "SaveLaunchProfileButton");
                await UiTestHost.WaitForAsync(() => Profiles(dialog).Items.Count == 2 &&
                    ProfileStatus(dialog).StartsWith("Saved Harbor", StringComparison.Ordinal));
                Assert.Equal(request, runspace.LatestExecutionRequestId);
                Assert.True(dialog.IsVisible);
                dialog.Close();
            }

            await using var second = await UiTestHost.LaunchMainWindowAsync(root.FullName);
            var vm = second.ViewModel;
            var fresh = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(path, token);
            await fresh.Session.AddLineBreakpointAsync(path, 3, cancellationToken: token);
            var before = fresh.LatestExecutionRequestId;
            var reopened = Open(second.Window, "DebugWithArgumentsMenuItem");
            await UiTestHost.WaitForAsync(() => Profiles(reopened).Items.Count == 2);
            Assert.True(string.IsNullOrEmpty(Box(reopened, "LaunchNamed").Text));
            Box(reopened, "LaunchProfileName").Text = "ridge DRY RUN";
            Click(reopened, "SaveLaunchProfileButton");
            Assert.Contains("already saved", ProfileStatus(reopened), StringComparison.Ordinal);

            Profiles(reopened).SelectedItem = preview;
            Click(reopened, "LoadLaunchProfileButton");
            Assert.Equal(working, Box(reopened, "LaunchDirectory").Text);
            Assert.Equal(args, Box(reopened, "LaunchNamed").Text);
            Assert.Equal("[15]", Box(reopened, "LaunchPositional").Text);
            Assert.Equal(before, fresh.LatestExecutionRequestId);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(reopened, "script-launch-profiles-reopened.png", second.ContentRoot)));
            Box(reopened, "LaunchPositional").Text = "[20]";
            Click(reopened, "SaveLaunchProfileButton");
            await UiTestHost.WaitForAsync(() => ProfileStatus(reopened).StartsWith("Saved Ridge", StringComparison.Ordinal));
            Assert.Equal(before, fresh.LatestExecutionRequestId);

            Click(reopened, "LaunchDebugButton");
            await UiTestHost.WaitForAsync(() => !reopened.IsVisible && fresh.IsDebuggerStopped && vm.RestartDebugCommand.CanExecute(null));
            Assert.Equal((path, 3), (fresh.CurrentDebuggerStop?.ScriptPath, fresh.CurrentDebuggerStop?.Line));
            Click(second.Window, "DebuggerPaneToolbarButton");
            await UiTestHost.WaitForAsync(() => second.Window.FindControl<DebuggerToolView>("InspectorDebuggerView") is { IsVisible: true });
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(second.Window, "script-launch-profile-breakpoint.png", second.ContentRoot)));
            await vm.StartOrContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !fresh.IsBusy &&
                fresh.ConsoleTranscript.Contains("North Ridge every 20 minutes; dry run: True", StringComparison.Ordinal));
            Assert.Contains(working, fresh.ConsoleTranscript, StringComparison.Ordinal);

            var remove = Open(second.Window, "RunWithArgumentsMenuItem");
            await UiTestHost.WaitForAsync(() => Profiles(remove).Items.Count == 2);
            Profiles(remove).SelectedItem = regular;
            Click(remove, "DeleteLaunchProfileButton");
            Assert.Equal(2, Profiles(remove).Items.Count);
            Click(remove, "DeleteLaunchProfileButton");
            await UiTestHost.WaitForAsync(() => Profiles(remove).Items.Count == 1);
            Assert.Equal(preview, Assert.Single(Profiles(remove).Items));
            Assert.Equal("[20]", Box(remove, "LaunchPositional").Text);
            Box(remove, "LaunchPositional").Text = "[99]";
            Profiles(remove).SelectedItem = preview;
            Click(remove, "LoadLaunchProfileButton");
            Assert.Equal("[20]", Box(remove, "LaunchPositional").Text);
            remove.Close();

            await vm.OpenDocumentFromPathAsync(otherPath, token);
            var other = Open(second.Window, "RunWithArgumentsMenuItem");
            await UiTestHost.WaitForAsync(() => ProfileStatus(other).StartsWith("Name and save", StringComparison.Ordinal));
            Assert.Empty(Profiles(other).Items);
            other.Close();
        }
        finally { root.Delete(recursive: true); }
    }

    private static TextBox Box(Window window, string name) => window.FindControl<TextBox>(name)!;
    private static ComboBox Profiles(Window window) => window.FindControl<ComboBox>("LaunchProfilesList")!;
    private static string ProfileStatus(Window window) => window.FindControl<TextBlock>("LaunchProfileStatus")!.Text ?? "";

    private static ScriptLaunchWindow Open(Window owner, string menuItem)
    {
        owner.FindControl<MenuItem>(menuItem)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(owner.OwnedWindows.OfType<ScriptLaunchWindow>());
    }

    private static void Click(Window window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
