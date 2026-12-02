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

public sealed class WorkspaceCallHierarchyUiTests
{
    [AvaloniaFact]
    public async Task ExploresCalleesReturnsToTheSelectedGroupAndJumpsToTheExactSite()
    {
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(Path.Combine(shell.ContentRoot, "scripts", "66h-Call-Hierarchy-Demo.ps1"), token);
        var window = shell.Window;
        var document = vm.SelectedDocument!;
        var offset = document.Text.LastIndexOf("Invoke-RelayAudit", StringComparison.Ordinal);
        var dialog = Open(window, offset);
        var groups = dialog.FindControl<ListBox>("CallGroups")!;
        var sites = dialog.FindControl<ListBox>("CallSites")!;
        var direction = dialog.FindControl<ComboBox>("CallDirection")!;
        var heading = dialog.FindControl<TextBlock>("CallHeading")!;
        await UiTestHost.WaitForAsync(() => heading.Text != "Finding verified calls...");
        Assert.Equal("Invoke-RelayAudit", heading.Text);
        Assert.True(groups.IsKeyboardFocusWithin);
        Assert.Equal("Script body", Assert.IsType<WorkspaceCallGroup>(groups.SelectedItem).Name);
        var location = dialog.FindControl<TextBlock>("CallLocation")!;
        Assert.StartsWith("66h-Call-Hierarchy-Demo.ps1:", location.Text);
        Assert.Contains(shell.ContentRoot, Assert.IsType<string>(ToolTip.GetTip(location)), StringComparison.Ordinal);

        direction.SelectedIndex = 1;
        await UiTestHost.WaitForAsync(() => groups.ItemCount == 2 && sites.ItemCount == 2);
        Assert.Equal("Test-RelayThreshold", Assert.IsType<WorkspaceCallGroup>(groups.SelectedItem).Name);
        sites.SelectedIndex = 1;
        var call = Assert.IsType<WorkspaceReference>(sites.SelectedItem);
        Assert.Contains("-Limit 60", call.Preview, StringComparison.Ordinal);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-call-hierarchy.png", shell.ContentRoot)));

        Assert.True(groups.Focus());
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => heading.Text == "Test-RelayThreshold" && groups.IsKeyboardFocusWithin);
        Assert.Equal("Get-RelaySample", Assert.IsType<WorkspaceCallGroup>(groups.SelectedItem).Name);
        Press(dialog, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.Equal("Invoke-RelayAudit", heading.Text);
        Assert.Equal(1, direction.SelectedIndex);
        Assert.Same(call, sites.SelectedItem);

        Assert.True(sites.Focus());
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && Editor(window).SelectionStart == call.Offset &&
            Editor(window).SelectedText == "Test-RelayThreshold");
        vm.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => Editor(window).CaretOffset == offset);
    }

    [AvaloniaFact]
    public async Task RefusesToExploreOrOpenAChangedCaller()
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var helperPath = Path.Combine(root.FullName, "Relay.ps1");
            var callerPath = Path.Combine(root.FullName, "Caller.ps1");
            await File.WriteAllTextAsync(helperPath, "function Get-RelaySample { 19 }", token);
            await File.WriteAllTextAsync(callerPath, """
                function Invoke-RelayAudit {
                    . "$PSScriptRoot/Relay.ps1"
                    Get-RelaySample
                }
                """, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(helperPath, token);
            var dialog = Open(shell.Window, "function ".Length);
            var groups = dialog.FindControl<ListBox>("CallGroups")!;
            var status = dialog.FindControl<TextBlock>("CallStatus")!;
            var heading = dialog.FindControl<TextBlock>("CallHeading")!;
            await UiTestHost.WaitForAsync(() => heading.Text != "Finding verified calls...");
            Assert.Equal("Get-RelaySample", heading.Text);
            Assert.Equal(1, groups.ItemCount);
            Assert.Equal("Invoke-RelayAudit", Assert.IsType<WorkspaceCallGroup>(groups.SelectedItem).Name);
            Assert.True(groups.Focus());
            Press(dialog, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => heading.Text == "Invoke-RelayAudit" && groups.IsEnabled);
            Press(dialog, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Assert.Equal("Get-RelaySample", heading.Text);
            await File.AppendAllTextAsync(callerPath, "\n# Changed after capture.", token);

            Press(dialog, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => status.Text?.Contains("source or runspace changed", StringComparison.Ordinal) == true);
            Assert.True(dialog.IsVisible);
            dialog.FindControl<Button>("OpenCallSite")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => groups.IsEnabled);
            Assert.True(dialog.IsVisible);
            Assert.Equal(helperPath, vm.SelectedDocument?.SourcePath);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == callerPath);
            Press(dialog, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static WorkspaceCallHierarchyWindow Open(Window window, int caret)
    {
        Assert.True(window.FindControl<DocumentAreaView>("DocumentArea")!.FocusActiveEditor());
        Editor(window).CaretOffset = caret;
        window.FindControl<MenuItem>("WorkspaceCallHierarchyMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(window.OwnedWindows.OfType<WorkspaceCallHierarchyWindow>());
    }

    private static TextEditor Editor(Window window) =>
        UiTestHost.FindRequiredDescendant<TextEditor>(window.GetVisualDescendants().OfType<DocumentEditorView>().Single());

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }
}
