using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SavedCommandHistoryUiTests
{
    [AvaloniaFact]
    public async Task SavedHistoryIsOptInAndRecallAcrossLaunchesDoesNotRunOrReplaceLiveHistory()
    {
        var token = TestContext.Current.CancellationToken;
        var profile = Directory.CreateTempSubdirectory("psa-saved-command-relaunch-");
        const string first = "[pscustomobject]@{ Station = 'North pier'; Latency = 28 }";
        const string saved = "$global:psaArchiveWitness = 42\n[pscustomobject]@{ Station = 'Harbor'; Latency = $global:psaArchiveWitness }";
        const string excluded = " Write-Output 'do not save this command'";
        try
        {
            var store = new JsonSavedCommandHistoryStore();
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
            {
                var vm = shell.ViewModel;
                await SubmitAsync(vm, "'before enabling'");
                Assert.Empty(vm.SavedHistory.Commands);
                Assert.False(File.Exists(Path.Combine(profile.FullName, "command-history.json")));
                var options = OpenSettings(shell.Window);
                var enable = options.FindControl<CheckBox>("SaveFutureCommands")!;
                Assert.False(enable.IsChecked);
                Assert.False(options.FindControl<CheckBox>("ClearSavedCommands")!.IsEnabled);
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(options, "command-history-opt-in.png", shell.ContentRoot)));
                options.Close();
                await UiTestHost.WaitForAsync(() => !options.IsVisible);
                Assert.False(vm.SavedHistory.Enabled);
                options = OpenSettings(shell.Window);
                options.FindControl<CheckBox>("SaveFutureCommands")!.IsChecked = true;
                Click(options.FindControl<Button>("ApplyHistorySettings")!);
                await UiTestHost.WaitForAsync(() => vm.SavedHistory.Enabled && vm.CanManageSavedCommandHistory);
                await SubmitAsync(vm, first);
                await vm.NewRunspaceCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => vm.Runspaces.Count == 2);
                await SubmitAsync(vm, saved);
                await SubmitAsync(vm, excluded);
                vm.SelectedDocument!.Text = "'editor run is not a saved command'";
                await vm.RunDocumentCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !vm.SelectedRunspace!.IsBusy &&
                    vm.SelectedRunspace.ResultRows.Contains("editor run is not a saved command"));
                await vm.FlushProfileWritesAsync();
                Assert.Equal([saved, first], (await store.LoadAsync(profile.FullName, token)).Commands.Select(command => command.Text));
                Assert.Contains(vm.SelectedRunspace!.CaptureCommandHistory(), entry => entry.Text == excluded);
            }

            await using var restored = await UiTestHost.LaunchMainWindowAsync(profile.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var owner = restored.ViewModel;
            var window = restored.Window;
            var runspace = Assert.Single(owner.Runspaces);
            var before = runspace.LatestExecutionRequestId;
            Assert.Empty(runspace.CaptureCommandHistory());
            Assert.Equal(2, owner.SavedHistory.Commands.Count);
            var box = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
            Assert.True(box.Focus());
            const string unsubmitted = "Select-Object -First 2";
            box.Text = unsubmitted;
            box.CaretIndex = 8;
            var history = OpenPicker(window);
            var list = history.FindControl<ListBox>("HistoryResults")!;
            Assert.Empty(list.Items);
            history.FindControl<ComboBox>("HistorySource")!.SelectedIndex = 3;
            Assert.Equal([saved, first], list.Items.Cast<CommandHistoryEntry>().Select(item => item.Text));
            history.FindControl<TextBox>("HistoryQuery")!.Text = "harbor";
            Assert.Equal(saved, Assert.IsType<CommandHistoryEntry>(Assert.Single(list.Items)).Text);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(history, "command-history-saved-recall.png", restored.ContentRoot)));
            history.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !history.IsVisible && box.IsFocused && box.Text == saved);
            Assert.Equal(before, runspace.LatestExecutionRequestId);
            var session = Assert.IsType<PowerShellSession>(runspace.Session);
            Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("psaArchiveWitness"));
            Assert.Empty(runspace.CaptureCommandHistory());
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.Equal(unsubmitted, box.Text);
            Assert.Equal(8, box.CaretIndex);

            window.KeyPress(Key.R, RawInputModifiers.Meta, PhysicalKey.R, null);
            window.KeyRelease(Key.R, RawInputModifiers.Meta, PhysicalKey.R, null);
            var quick = UiTestHost.FindRequiredDescendant<TextBox>(window, "QuickHistoryQuery");
            Assert.True(quick.IsFocused);
            window.KeyTextInput("harbor");
            Assert.Equal("Saved: runspace2", UiTestHost.FindRequiredDescendant<TextBlock>(window, "QuickHistorySource").Text);
            Click(UiTestHost.FindRequiredDescendant<Button>(window, "QuickHistoryRecallButton"));
            Assert.Equal(saved, box.Text);
            Assert.True(box.IsFocused);
            Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("psaArchiveWitness"));
            Assert.Empty(runspace.CaptureCommandHistory());
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.Equal(unsubmitted, box.Text);
            Assert.Equal(8, box.CaretIndex);

            var clearing = OpenSettings(window);
            clearing.FindControl<CheckBox>("ClearSavedCommands")!.IsChecked = true;
            Click(clearing.FindControl<Button>("ApplyHistorySettings")!);
            await UiTestHost.WaitForAsync(() => owner.SavedHistory.Commands.Count == 0 && owner.CanManageSavedCommandHistory);
            Assert.True((await store.LoadAsync(profile.FullName, token)).Enabled);
            Assert.Equal(unsubmitted, box.Text);
            var disabling = OpenSettings(window);
            disabling.FindControl<CheckBox>("SaveFutureCommands")!.IsChecked = false;
            Click(disabling.FindControl<Button>("ApplyHistorySettings")!);
            await UiTestHost.WaitForAsync(() => !owner.SavedHistory.Enabled && owner.CanManageSavedCommandHistory);
            await SubmitAsync(owner, "'after disabling'");
            await owner.FlushProfileWritesAsync();
            var disabled = await store.LoadAsync(profile.FullName, token);
            Assert.False(disabled.Enabled);
            Assert.Empty(disabled.Commands);
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task DisablingWaitsForAnOlderDiskWriteAndPreventsAStaleArchiveFromReappearing()
    {
        var token = TestContext.Current.CancellationToken;
        var profile = Directory.CreateTempSubdirectory("psa-saved-command-race-");
        var store = new DelayedSavedCommandStore();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName,
                services => services.AddSingleton<ISavedCommandHistoryStore>(store),
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            Assert.True(await vm.UpdateSavedHistorySettingsAsync(enabled: true, clear: false));
            Task<bool>? disabling = null;
            try
            {
                await SubmitAsync(vm, "'pending command'");
                await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
                await SubmitAsync(vm, "'newer queued command'");
                disabling = vm.UpdateSavedHistorySettingsAsync(enabled: false, clear: true);
                Assert.False(disabling.IsCompleted);
                await SubmitAsync(vm, "'submitted while disabling'");
            }
            finally { store.Release.TrySetResult(); }
            Assert.True(await disabling!);
            await vm.FlushProfileWritesAsync();
            Assert.False(vm.SavedHistory.Enabled);
            var read = await new JsonSavedCommandHistoryStore().LoadAsync(profile.FullName, token);
            Assert.False(read.Enabled);
            Assert.Empty(read.Commands);
            Assert.Equal(3, vm.SelectedRunspace!.CaptureCommandHistory().Count);
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ASecondWindowWithoutTheProfileLeaseCannotReadOrWriteSavedCommands()
    {
        var token = TestContext.Current.CancellationToken;
        var profile = Directory.CreateTempSubdirectory("psa-saved-command-profile-lease-");
        try
        {
            await new JsonSavedCommandHistoryStore().SaveAsync(profile.FullName,
                new(true, [new("'profile command'", "primary")]), token);
            await using var primary = await UiTestHost.LaunchMainWindowAsync(profile.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            Assert.Equal("'profile command'", Assert.Single(primary.ViewModel.SavedHistory.Commands).Text);
            await using var secondary = await UiTestHost.LaunchMainWindowAsync(profile.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            Assert.False(secondary.ViewModel.CanManageSavedCommandHistory);
            Assert.Empty(secondary.ViewModel.SavedHistory.Commands);
            Assert.False(await secondary.ViewModel.UpdateSavedHistorySettingsAsync(enabled: true, clear: true));
            await SubmitAsync(secondary.ViewModel, "'secondary command'");
            Assert.Equal("'profile command'", Assert.Single((await new JsonSavedCommandHistoryStore()
                .LoadAsync(profile.FullName, token)).Commands).Text);
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task SavedHistoryNeverIncludesAMaskedPromptResponseOrResult()
    {
        var token = TestContext.Current.CancellationToken;
        var profile = Directory.CreateTempSubdirectory("psa-saved-command-host-prompt-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            Assert.True(await vm.UpdateSavedHistorySettingsAsync(enabled: true, clear: false));
            const string command = "$value = Read-Host -MaskInput -Prompt 'Synthetic value'; \"length:$($value.Length)\"";
            const string answer = "fixture-only-secret";
            runspace.CommandText = command;
            await vm.RunCommandCommand.ExecuteAsync(null);
            var prompt = UiTestHost.FindRequiredDescendant<HostPromptCard>(shell.Window);
            var input = prompt.FindControl<TextBox>("HostPromptInput")!;
            await UiTestHost.WaitForAsync(() => input.IsFocused && runspace.PendingHostPrompt?.Kind == HostPromptKind.SecureText);
            Assert.NotEqual(default, input.PasswordChar);
            shell.Window.KeyTextInput(answer);
            shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            shell.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains($"length:{answer.Length}", StringComparison.Ordinal));
            await vm.FlushProfileWritesAsync();
            var onDisk = await new JsonSavedCommandHistoryStore().LoadAsync(profile.FullName, token);
            Assert.Equal(command, Assert.Single(onDisk.Commands).Text);
            Assert.DoesNotContain(answer, await File.ReadAllTextAsync(Path.Combine(profile.FullName, "command-history.json"), token));
        }
        finally { profile.Delete(recursive: true); }
    }

    private static CommandHistorySettingsWindow OpenSettings(Window owner)
    {
        owner.FindControl<MenuItem>("CommandHistorySettingsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(owner.OwnedWindows.OfType<CommandHistorySettingsWindow>());
    }

    private static CommandHistoryWindow OpenPicker(Window owner)
    {
        owner.FindControl<MenuItem>("CommandHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(owner.OwnedWindows.OfType<CommandHistoryWindow>());
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task SubmitAsync(MainWindowViewModel owner, string command)
    {
        var runspace = owner.SelectedRunspace!;
        runspace.CommandText = command;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    private sealed class DelayedSavedCommandStore : ISavedCommandHistoryStore
    {
        private readonly JsonSavedCommandHistoryStore _store = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SavedCommandHistory> LoadAsync(string root, CancellationToken token = default) => _store.LoadAsync(root, token);

        public async Task SaveAsync(string root, SavedCommandHistory archive, CancellationToken token = default)
        {
            if (archive.Commands is [{ Text: "'pending command'" }])
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            }
            await _store.SaveAsync(root, archive, token);
        }
    }
}
