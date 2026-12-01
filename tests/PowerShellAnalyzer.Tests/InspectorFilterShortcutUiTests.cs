using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorFilterShortcutUiTests
{
    [AvaloniaTheory]
    [InlineData(false, RawInputModifiers.Control)]
    [InlineData(true, RawInputModifiers.Meta)]
    public async Task FindTargetsTheFocusedPropertySheetWithoutLosingAnInlineEdit(bool docked, RawInputModifiers findModifier)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = docked ? 1200 : 940;
        window.Height = 740;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(owner.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var outputProperties = workspace.FindControl<Border>("OutputPropertiesPane")!;
        if (docked)
        {
            runspace.IsPropertiesDockedInOutput = true;
            await UiTestHost.WaitForAsync(() => outputProperties.IsEffectivelyVisible);
        }
        Assert.Equal(docked, outputProperties.GetVisualDescendants().Contains(inspector));

        runspace.CommandText = "[pscustomobject]@{ Name = 'North beacon'; Zone = 'Ridge access'; Status = 'Ready'; Capacity = 42 }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorEntries.Count == 4);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editorFind = editor.FindControl<TextBox>("FindTextBox")!;
        var captured = runspace.CurrentInspectorSnapshot;
        var entry = Assert.Single(runspace.InspectorEntries, item => item.Name == "Status");
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromItem(entry));
        list.SelectedItem = entry;
        Assert.True(row.Focus());
        Assert.False(editorFind.IsEffectivelyVisible);

        Press(Key.F, PhysicalKey.F, findModifier);
        Assert.True(filter.IsFocused);
        Assert.False(editorFind.IsEffectivelyVisible);
        Assert.Same(entry, runspace.SelectedInspectorEntry);
        window.KeyTextInput("Ready");
        await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Count == 1);
        Assert.Same(entry, Assert.Single(runspace.InspectorEntries));
        Assert.Same(captured, runspace.CurrentInspectorSnapshot);
        Press(Key.F, PhysicalKey.F, findModifier);
        Assert.Equal("Ready", filter.SelectedText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            docked ? "properties-find-output-dock.png" : "properties-find-side.png", shell.ContentRoot)));

        Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        Assert.Same(entry, runspace.ActiveInspectorEntry);
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => entry.IsEditing && list.GetVisualDescendants().OfType<TextBox>().Any(box => box.IsFocused));
        var draft = Assert.Single(list.GetVisualDescendants().OfType<TextBox>(), box => box.IsFocused);
        window.KeyTextInput("Unsaved inspector draft");
        var pending = draft.Text;
        var caret = draft.CaretIndex;
        Press(Key.F, PhysicalKey.F, findModifier);
        Assert.True(draft.IsFocused);
        Assert.True(entry.IsEditing);
        Assert.Equal(pending, draft.Text);
        Assert.Equal(caret, draft.CaretIndex);
        Assert.Equal("Ready", entry.DisplayValue);
        Assert.Equal("Ready", filter.Text);
        Assert.False(editorFind.IsEffectivelyVisible);
        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !entry.IsEditing);

        Assert.True(editor.FocusEditor());
        Press(Key.F, PhysicalKey.F, findModifier);
        Assert.True(editorFind.IsFocused);
        Assert.Equal("Ready", runspace.InspectorSearchText);
        Assert.Same(captured, runspace.CurrentInspectorSnapshot);

        void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifier = RawInputModifiers.None)
        {
            window.KeyPress(key, modifier, physicalKey, null);
            window.KeyRelease(key, modifier, physicalKey, null);
        }
    }
}
