using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DocumentMapUiTests
{
    [AvaloniaFact]
    public async Task OpensOutlineWithKeyboardAndJumpsToTheExactNestedDraftDeclaration()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 800;
        window.Height = 615;
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        document.Text = """
            #region @1 Inspection checks
            function Get-Station {
                $name = 'North Relay'
                $name
            }

            #region Formatting
            class HealthReport {
                [string] Format() { return 'Nominal' }
            }
            filter Select-Healthy { $_ }
            #endregion
            #endregion
            #region @2 Output
            function Get-Station { 'South Relay' }
            #endregion
            throw 'Outline must not run this script'
            """;
        await owner.ParseDocumentCommand.ExecuteAsync(null);
        var editor = ActiveEditor(window);
        await UiTestHost.WaitForAsync(() => editor.TextArea.LeftMargins.OfType<FoldingMargin>().SingleOrDefault() is { } margin &&
            margin.FoldingManager.AllFoldings.Any());
        var manager = editor.TextArea.LeftMargins.OfType<FoldingMargin>().Single().FoldingManager;
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        editor.CaretOffset = document.Text.IndexOf("'North Relay'", StringComparison.Ordinal);
        var original = editor.CaretOffset;
        Assert.True(area.FocusActiveEditor());
        var sidebar = window.FindControl<WorkbenchSidebarView>("WorkbenchSidebar")!;
        var list = sidebar.FindControl<ListBox>("DocumentMapList")!;
        Press(window, Key.U, PhysicalKey.U, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(owner.ShowDocumentMap);
        await UiTestHost.WaitForAsync(() => owner.DocumentMapStatus != "Reading outline...");
        Assert.True(list.IsKeyboardFocusWithin, $"Outline focus: {window.FocusManager?.GetFocusedElement()}; visible: {list.IsEffectivelyVisible}");
        Assert.True(list.ItemCount == 8, $"{owner.DocumentMapStatus}: {string.Join(", ", owner.DocumentMapRows.Select(row => row.Name))}");
        Assert.False(sidebar.FindControl<TreeView>("SidebarExplorerTree")!.IsEffectivelyVisible);
        Assert.Equal(["@1 Inspection checks", "Get-Station", "Formatting", "HealthReport", "Format", "Select-Healthy", "@2 Output", "Get-Station"],
            owner.DocumentMapRows.Select(row => row.Name).ToArray());
        Assert.Equal([5, 14, 14, 23, 32, 23, 5, 14], owner.DocumentMapRows.Select(row => row.Indent).ToArray());
        Assert.Same(owner.DocumentMapRows[1], Assert.Single(owner.DocumentMapRows, row => row.IsCurrent));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "document-outline-800.png", shell.ContentRoot)));

        var destination = document.Text.LastIndexOf("Get-Station", StringComparison.Ordinal);
        var fold = manager.AllFoldings.Single(item => item.StartOffset < destination && destination < item.EndOffset);
        fold.IsFolded = true;
        Press(window, Key.End, PhysicalKey.End);
        Assert.Same(owner.DocumentMapRows[^1], list.SelectedItem);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == destination && area.ActiveEditorHasFocus());
        Assert.False(fold.IsFolded);
        Assert.Same(owner.DocumentMapRows[^1], Assert.Single(owner.DocumentMapRows, row => row.IsCurrent));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "document-outline-jump-800.png", shell.ContentRoot)));
        owner.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == original && area.ActiveEditorHasFocus());
        Press(window, Key.E, PhysicalKey.E, RawInputModifiers.Meta | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !owner.ShowDocumentMap && sidebar.FindControl<TreeView>("SidebarExplorerTree")!.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task SwitchesDraftsAndRetiresPublishedRowsImmediatelyAfterEditOrHide()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var sidebar = shell.Window.FindControl<WorkbenchSidebarView>("WorkbenchSidebar")!;
        var docs = owner.SelectedDocument!;
        docs.Text = "function Get-First {}";
        Press(shell.Window, Key.U, PhysicalKey.U, RawInputModifiers.Meta | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => owner.DocumentMapRows.Count == 1);
        var stale = owner.DocumentMapRows[0];
        docs.Text = "function Get-Changed {}";
        Assert.Empty(owner.DocumentMapRows);
        Assert.False(owner.NavigateToDocumentMapRow(stale));

        owner.NewDocumentCommand.Execute(null);
        owner.SelectedDocument!.Text = "#region @3 Current workspace draft\nfilter Select-Fresh { $_ }\n#endregion";
        await UiTestHost.WaitForAsync(() => owner.DocumentMapRows.Count == 2);
        Assert.Equal("Select-Fresh", owner.DocumentMapRows[1].Name);
        Assert.False(owner.NavigateToDocumentMapRow(stale));
        owner.IsFileExplorerVisible = false;
        Assert.Empty(owner.DocumentMapRows);
        Assert.False(sidebar.IsEffectivelyVisible);
        owner.SelectedDocument = docs;
        Press(shell.Window, Key.U, PhysicalKey.U, RawInputModifiers.Meta | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => owner.DocumentMapRows.SingleOrDefault()?.Name == "Get-Changed" && sidebar.IsEffectivelyVisible);
    }

    private static TextEditor ActiveEditor(Window window) =>
        UiTestHost.FindRequiredDescendant<TextEditor>(window.GetVisualDescendants().OfType<DocumentEditorView>().Single());

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
