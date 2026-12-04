using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceReferenceUiTests
{
    [AvaloniaFact]
    public async Task FindReferencesFromAPrefixedCallSelectsTheExactAliasInAnotherFile()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string import = "Import-Module -Name \"$PSScriptRoot/Network.psd1\" -Prefix Lab\n";
        const string alias = "LabgpRoute";
        const string qualified = "Network\\Get-LabPsaRouteStatus";
        var other = Path.Combine(files.Root, "Night.ps1");
        await File.WriteAllTextAsync(files.CallerPath, import + qualified + " -Region 'East Lab'", token);
        await File.WriteAllTextAsync(other, import + alias + " -Region West", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        Assert.True(area.FocusActiveEditor());
        ActiveEditor(window).CaretOffset = import.Length + 12;
        Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Shift);
        var dialog = Assert.Single(window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
        var list = dialog.FindControl<ListBox>("ReferenceList")!;
        await UiTestHost.WaitForAsync(() => list.ItemCount == 3 && list.IsKeyboardFocusWithin);
        var selected = Assert.Single(list.Items.OfType<WorkspaceReference>(), row => row.Kind == "Prefixed alias");
        Assert.Equal(other, selected.Source.Path);
        Assert.Equal(alias, selected.Source.Text.Substring(selected.Offset, selected.Length));
        list.SelectedItem = selected;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "prefixed-workspace-references.png", shell.ContentRoot)));
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.SourcePath == other && ActiveEditor(window).SelectedText == alias);
        vm.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(caller, vm.SelectedDocument) && area.ActiveEditorHasFocus());
        Assert.Equal(import.Length + 12, ActiveEditor(window).CaretOffset);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ParameterReferenceShortcutSelectsTheExactSplatKeyInAnotherFile()
    {
        var token = TestContext.Current.CancellationToken;
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var helper = Path.Combine(root.FullName, "Relay.ps1");
            var caller = Path.Combine(root.FullName, "Day.ps1");
            var splat = Path.Combine(root.FullName, "Night.ps1");
            const string prologue = ". \"$PSScriptRoot/Relay.ps1\"\n";
            const string command = prologue + "Get-RelayReport -Timeout:12 -Station 'East relay'";
            const string splatted = prologue + "$options = @{ 'Delay' = 20; Station = 'South relay' }\nGet-RelayReport @options";
            await File.WriteAllTextAsync(helper, "function Get-RelayReport { param([Alias('Delay')][int] $Timeout, $Station); throw 'Do not execute' }", token);
            await File.WriteAllTextAsync(caller, command, token);
            await File.WriteAllTextAsync(splat, splatted, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(caller, token);
            var origin = vm.SelectedDocument!;
            var offset = command.IndexOf("-Timeout", StringComparison.Ordinal) + 2;
            var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
            Assert.True(area.FocusActiveEditor());
            ActiveEditor(window).CaretOffset = offset;
            Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Shift);

            var picker = Assert.Single(window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
            var list = picker.FindControl<ListBox>("ReferenceList")!;
            await UiTestHost.WaitForAsync(() => list.ItemCount == 3 && list.IsKeyboardFocusWithin);
            Assert.Contains("2 verified argument sites", picker.FindControl<TextBlock>("ReferenceHeading")!.Text);
            var row = Assert.Single(list.Items.OfType<WorkspaceReference>(), item => item.Kind == "Splat key");
            Assert.Equal(splat, row.Source.Path);
            list.SelectedItem = row;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(picker, "workspace-parameter-references.png", shell.ContentRoot)));
            // Enter can close the picker while the headless backend drains input jobs.
            picker.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible && vm.SelectedDocument?.SourcePath == splat &&
                ActiveEditor(window).SelectedText == "'Delay'");
            vm.NavigateSourceBackCommand.Execute(null);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(origin, vm.SelectedDocument) &&
                area.ActiveEditorHasFocus() && ActiveEditor(window).CaretOffset == offset);
            Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task KeyboardFindsWorkspaceCallsAndSelectsTheExactWordWithBackNavigation()
    {
        var token = TestContext.Current.CancellationToken;
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var helperPath = Path.Combine(root.FullName, "Relay.ps1");
            var diskPath = Path.Combine(root.FullName, "Get-RelaySummary.ps1");
            const string helperText = "# Telemetry helpers\nfunction Get-PsaRelayStatus { 'ready' }";
            const string diskText = "# Daily operations\n. \"$PSScriptRoot/Relay.ps1\"\nGet-PsaRelayStatus";
            await File.WriteAllTextAsync(helperPath, helperText, token);
            await File.WriteAllTextAsync(diskPath, diskText, token);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Test-Relay.ps1"),
                ". \"$PSScriptRoot/Relay.ps1\"\nGet-PsaRelayStatus # smoke check", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(helperPath, token);
            var origin = vm.SelectedDocument!;
            var offset = helperText.IndexOf("Get-PsaRelayStatus", StringComparison.Ordinal);
            var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
            Assert.True(area.FocusActiveEditor());
            ActiveEditor(window).CaretOffset = offset;
            Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Shift);

            var picker = Assert.Single(window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
            var list = picker.FindControl<ListBox>("ReferenceList")!;
            await UiTestHost.WaitForAsync(() => picker.FindControl<TextBlock>("ReferenceStatus")!.Text is not null);
            Assert.Equal(3, list.ItemCount);
            Assert.True(list.IsKeyboardFocusWithin);
            Assert.Equal(diskPath, Assert.IsType<WorkspaceReference>(list.SelectedItem).Source.Path);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(picker, "workspace-find-references.png", shell.ContentRoot)));
            picker.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible && vm.SelectedDocument?.SourcePath == diskPath &&
                ActiveEditor(window).SelectedText == "Get-PsaRelayStatus");
            vm.NavigateSourceBackCommand.Execute(null);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(origin, vm.SelectedDocument) &&
                area.ActiveEditorHasFocus() && ActiveEditor(window).CaretOffset == offset);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task MenuFindsReferencesButAChangedClosedCallerCannotBeOpenedAtAStaleOffset()
    {
        var token = TestContext.Current.CancellationToken;
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var helperPath = Path.Combine(root.FullName, "Relay.ps1");
            var callerPath = Path.Combine(root.FullName, "Caller.ps1");
            const string text = "function Get-PsaRelayStatus {}";
            await File.WriteAllTextAsync(helperPath, text, token);
            await File.WriteAllTextAsync(callerPath, ". \"$PSScriptRoot/Relay.ps1\"\nGet-PsaRelayStatus", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(helperPath, token);
            Assert.True(window.FindControl<DocumentAreaView>("DocumentArea")!.FocusActiveEditor());
            ActiveEditor(window).CaretOffset = "function ".Length;
            window.FindControl<MenuItem>("FindReferencesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            var picker = Assert.Single(window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
            var list = picker.FindControl<ListBox>("ReferenceList")!;
            await UiTestHost.WaitForAsync(() => list.ItemCount == 2);
            await File.WriteAllTextAsync(callerPath, "# Caller changed after indexing\n" + await File.ReadAllTextAsync(callerPath, token), token);
            picker.FindControl<Button>("OpenReferenceButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => picker.FindControl<TextBlock>("ReferenceStatus")!.Text?.Contains(
                "source or runspace changed", StringComparison.Ordinal) == true);
            Assert.True(picker.IsVisible);
            Assert.Equal(helperPath, vm.SelectedDocument!.SourcePath);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == callerPath);
            Press(picker, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static TextEditor ActiveEditor(Window window) =>
        UiTestHost.FindRequiredDescendant<TextEditor>(window.GetVisualDescendants().OfType<DocumentEditorView>().Single());

    private static void Press(Window window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        if (window.IsVisible)
            window.KeyRelease(key, modifiers, physicalKey, null);
    }
}
