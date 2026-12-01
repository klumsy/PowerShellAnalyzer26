using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerDictionaryWatchUiTests
{
    [AvaloniaFact]
    public async Task PinnedDictionaryWatchFollowsStopsAndRetainsLastValueWhenKeyDisappears()
    {
        const string expression = "$config['report'].Name";
        const string source = """
            function Invoke-MapWatch {
                $config = [ordered]@{ Report = [pscustomobject]@{ Name = 'North relay' } }
                $null = $config
                $config['Report'].Name = 'South relay'
                $null = $config
                $config.Remove('Report')
                $null = $config
            }
            Invoke-MapWatch
            """;
        var directory = Directory.CreateTempSubdirectory("psa-dictionary-watch-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(directory.FullName, "dictionary-watch.ps1");
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1130;
            window.Height = 900;
            window.SetInspectorPaneWidth(330);
            var runspace = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(path, token);
            foreach (var line in new[] { 3, 5, 7 })
            {
                Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, line, cancellationToken: token));
            }

            runspace.WatchExpressionInput = expression;
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
            var watch = Assert.Single(runspace.WatchEntries);
            Assert.Equal(DebuggerWatchEvaluationState.Deferred, watch.EvaluationState);
            vm.TogglePinWatchEntryCommand.Execute(watch);
            window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var tool = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            var pins = tool.FindControl<ListBox>("PinnedWatchList")!;

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await WaitForAsync(3, "North relay", DebuggerWatchEvaluationState.Ready);
            Assert.Equal("North relay", watch.RawValue);
            Assert.Same(watch, Assert.Single(pins.Items));
            Assert.True(pins.IsEffectivelyVisible);
            var transcript = runspace.ConsoleTranscript;
            var document = vm.SelectedDocument!;

            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await WaitForAsync(5, "South relay", DebuggerWatchEvaluationState.Ready);
            Assert.Equal("South relay", watch.RawValue);
            Assert.Same(watch, Assert.Single(runspace.PinnedWatchEntries));
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            await UiTestHost.WaitForAsync(() => pins.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block is { IsEffectivelyVisible: true, Text: "South relay" }));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-pinned-dictionary-watch.png", shell.ContentRoot)));

            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await WaitForAsync(7, "South relay", DebuggerWatchEvaluationState.ManualOnly);
            Assert.True(watch.IsStale);
            Assert.Null(watch.RawValue);
            Assert.Same(watch, Assert.Single(runspace.WatchEntries));
            Assert.Equal(expression, watch.Expression);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            Assert.Equal(source, document.Text);
            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

            Task WaitForAsync(int line, string value, DebuggerWatchEvaluationState state) =>
                UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Line == line &&
                    watch.DisplayValue == value && watch.EvaluationState == state);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
