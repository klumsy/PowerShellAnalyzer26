using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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

    private static ScriptLaunchWindow Open(Window owner, string menuItem)
    {
        owner.FindControl<MenuItem>(menuItem)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(owner.OwnedWindows.OfType<ScriptLaunchWindow>());
    }

    private static void Click(Window window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
