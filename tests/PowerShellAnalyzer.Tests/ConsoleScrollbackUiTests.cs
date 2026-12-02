using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ConsoleScrollbackUiTests
{
    [AvaloniaFact]
    public async Task KeepsPausedScrollbackInEachRunspaceWhileOutputContinuesAndResumesAtTheTail()
    {
        var directory = Directory.CreateTempSubdirectory("psa-console-gate-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var gate = Path.Combine(directory.FullName, "continue");
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            var owner = vm.SelectedRunspace!;
            var menuItem = window.FindControl<MenuItem>("ConsoleScrollingMenuItem")!;
            var transcript = UiTestHost.FindRequiredDescendant<ListBox>(window, "TranscriptHistoryList");
            var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(transcript);
            var resume = UiTestHost.FindRequiredDescendant<Button>(window, "ResumeConsoleScrollingButton");
            var startup = "1..110 | ForEach-Object { 'Relay sample {0:D3}  |  nominal' -f $_ }";
            owner.CommandText = startup;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && AtBottom());
            var older = owner.TranscriptBlocks.Single(block => block.CommandText == startup);
            scroll.Offset = new Vector(0, 245);
            await UiTestHost.WaitForAsync(() => scroll.Offset.Y is > 244 and < 246);
            menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => resume.IsEffectivelyVisible && owner.IsConsoleScrollPaused);
            var before = scroll.Offset.Y;
            Assert.Equal("Resume Console Scrolling", menuItem.Header);

            owner.CommandText = $$"""
                'live pipeline started'
                while (-not [System.IO.File]::Exists('{{gate.Replace("'", "''", StringComparison.Ordinal)}}')) { Start-Sleep -Milliseconds 25 }
                1..55 | ForEach-Object { "streaming row $_" }
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => owner.IsBusy &&
                owner.TranscriptBlocks.Last().OutputTranscriptText.Contains("live pipeline started", StringComparison.Ordinal));
            Assert.Same(older, owner.SelectedTranscriptBlock);
            Assert.InRange(scroll.Offset.Y, before - 1, before + 1);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "console-paused-scrollback.png", shell.ContentRoot)));

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !ReferenceEquals(owner, vm.SelectedRunspace) && !resume.IsEffectivelyVisible);
            Assert.False(vm.SelectedRunspace!.IsConsoleScrollPaused);
            vm.SelectedRunspace = owner;
            await UiTestHost.WaitForAsync(() => resume.IsEffectivelyVisible && Math.Abs(scroll.Offset.Y - before) < 1);
            owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
            owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
            await UiTestHost.WaitForAsync(() => resume.IsEffectivelyVisible && Math.Abs(scroll.Offset.Y - before) < 1);

            await File.WriteAllTextAsync(gate, "", token);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy &&
                owner.TranscriptBlocks.Last().OutputTranscriptText.Contains("streaming row 55", StringComparison.Ordinal));
            Assert.Same(older, owner.SelectedTranscriptBlock);
            Assert.InRange(scroll.Offset.Y, before - 1, before + 1);
            Click(window, resume);
            await UiTestHost.WaitForAsync(() => !resume.IsEffectivelyVisible && AtBottom());
            Assert.False(owner.IsConsoleScrollPaused);
            Assert.Same(owner.TranscriptBlocks.Last(), owner.SelectedTranscriptBlock);
            Assert.Equal("Pause Console Scrolling", menuItem.Header);

            menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            owner.CommandText = "cls";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && scroll.Offset.Y == 0);
            Assert.DoesNotContain(older, owner.TranscriptBlocks);
            Assert.True(owner.IsConsoleScrollPaused);
            Assert.Equal(default, owner.ConsoleScrollbackOffset);

            bool AtBottom() => scroll.Extent.Height > scroll.Viewport.Height &&
                scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1;
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SavesTheInvokingRunspaceAndDoesNotOverwriteOrIncludeLaterOutput()
    {
        var directory = Directory.CreateTempSubdirectory("psa-console-save-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(directory.FullName, "transcript.txt");
            var pendingPick = new TaskCompletionSource<string?>();
            var picker = new TranscriptPicker { Pick = () => pendingPick.Task };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var vm = shell.ViewModel;
            var owner = vm.SelectedRunspace!;
            await RunAsync(owner, """
                $secret = ConvertTo-SecureString ('PSA_' + 'fixture_secret') -AsPlainText -Force
                [pscredential]::new('fixture-user', $secret)
                """);
            const string command = "Write-Warning ('gate' + ' opened'); 'north' + ' relay'";
            await RunAsync(owner, command);
            var block = owner.TranscriptBlocks.Single(item => item.CommandText == command);
            block.IsExpanded = false;
            var save = shell.Window.FindControl<MenuItem>("SaveConsoleTranscriptMenuItem")!;
            save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1, picker.Calls);
            await RunAsync(owner, "'added after the capture'");
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var peer = vm.SelectedRunspace!;
            await RunAsync(peer, "'peer output'");
            pendingPick.SetResult(path);
            await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Saved Console transcript", StringComparison.Ordinal));
            var exported = await File.ReadAllTextAsync(path, token);
            Assert.Contains(command, exported, StringComparison.Ordinal);
            Assert.Contains("WARNING: gate opened", exported, StringComparison.Ordinal);
            Assert.Contains("north relay", exported, StringComparison.Ordinal);
            Assert.Contains("<credential>", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("PSA_fixture_secret", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("added after the capture", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("peer output", exported, StringComparison.Ordinal);
            Assert.False(block.IsExpanded);
            Assert.Same(peer, vm.SelectedRunspace);

            picker.Pick = () => Task.FromResult<string?>(path);
            save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Could not save Console transcript", StringComparison.Ordinal));
            Assert.Equal(exported, await File.ReadAllTextAsync(path, token));

            async Task RunAsync(RunspaceTabViewModel runspace, string text)
            {
                runspace.CommandText = text;
                await vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TranscriptBlocks.Any(item => item.CommandText == text));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Click(TopLevel window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private sealed class TranscriptPicker : IWorkspacePathPicker
    {
        public required Func<Task<string?>> Pick { get; set; }
        public int Calls { get; private set; }
        public Task<string?> PickConsoleTranscriptPathAsync(Window owner)
        {
            Calls++;
            return Pick();
        }

        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    }
}
