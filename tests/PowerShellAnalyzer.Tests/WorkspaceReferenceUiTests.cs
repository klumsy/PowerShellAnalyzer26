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
            Press(picker, Key.Enter, PhysicalKey.Enter);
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
