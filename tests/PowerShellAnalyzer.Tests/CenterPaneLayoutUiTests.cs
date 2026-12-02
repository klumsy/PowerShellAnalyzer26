using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CenterPaneLayoutUiTests
{
    [AvaloniaFact]
    public async Task MaximizeEitherPaneAndRestoreItsExactSplitSizeAndDrafts()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var center = window.FindControl<Grid>("CenterWorkbenchGrid")!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        var splitter = window.FindControl<GridSplitter>("EditorSplitter")!;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var command = UiTestHost.FindRequiredDescendant<TextBox>(workspace, "CommandBox");
        document.Text = "'unsaved source'";
        runspace.CommandText = "'unsubmitted command'";
        center.RowDefinitions[0].Height = new GridLength(3, GridUnitType.Star);
        center.RowDefinitions[2].Height = new GridLength(2, GridUnitType.Star);
        var originalRunspaceHeight = center.RowDefinitions[0].Height;
        var originalEditorHeight = center.RowDefinitions[2].Height;

        await UiTestHost.WaitForAsync(() => splitter.Bounds.Height > 0);
        Assert.True(command.Focus());
        Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control | RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => IsFullHeight(area) && !workspace.IsEffectivelyVisible);
        Assert.False(splitter.IsEffectivelyVisible);
        Assert.True(area.ActiveEditorHasFocus());
        Assert.Equal(document.Text, Assert.Single(Editors()).Text);

        Press(window, Key.P, PhysicalKey.P, RawInputModifiers.Meta);
        await UiTestHost.WaitForAsync(() => workspace.IsEffectivelyVisible && command.IsFocused);
        AssertBalanced();
        Assert.Equal("'unsubmitted command'", command.Text);

        ClickMenu("CenterMaximizeRunspaceMenuItem");
        await UiTestHost.WaitForAsync(() => IsFullHeight(workspace) && !area.IsEffectivelyVisible);
        Assert.False(splitter.IsEffectivelyVisible);
        Press(window, Key.E, PhysicalKey.E, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => area.IsEffectivelyVisible && area.ActiveEditorHasFocus());
        AssertBalanced();
        Assert.Equal("'unsaved source'", document.Text);

        bool IsFullHeight(Control pane) => Math.Abs(pane.Bounds.Height - center.Bounds.Height) <= 1;
        IEnumerable<TextEditor> Editors() => area.GetVisualDescendants().OfType<TextEditor>().Where(control => control.IsEffectivelyVisible);
        void ClickMenu(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        void AssertBalanced()
        {
            Assert.True(splitter.IsVisible && area.IsVisible && workspace.IsVisible);
            Assert.Equal(originalRunspaceHeight, center.RowDefinitions[0].Height);
            Assert.Equal(originalEditorHeight, center.RowDefinitions[2].Height);
        }
    }

    [AvaloniaFact]
    public async Task ScriptPromptsRevealTheRunspaceAndCannotBeMaximizedAway()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        var promptField = UiTestHost.FindRequiredDescendant<HostPromptCard>(workspace).FindControl<TextBox>("HostPromptInput")!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        document.Text = "$answer = Read-Host -Prompt 'Answer from a maximized editor'; 'received:' + $answer";
        var maximize = window.FindControl<MenuItem>("CenterMaximizeEditorMenuItem")!;
        maximize.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.False(workspace.IsVisible);
        await shell.ViewModel.RunDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => workspace.IsEffectivelyVisible && promptField.IsEffectivelyVisible && promptField.IsFocused);
        maximize.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(workspace.IsVisible && area.IsVisible);
        window.KeyTextInput("visible");
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("received:visible"));
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
