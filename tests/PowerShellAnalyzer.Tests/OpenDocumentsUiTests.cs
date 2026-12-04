using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class OpenDocumentsUiTests
{
    [AvaloniaFact]
    public async Task SearchSelectsTheExactDirtyTabAndCtrlTabReturnsToItsPreviousEditor()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var north = Path.Combine(Directory.CreateDirectory(Path.Combine(files.Root, "North stations")).FullName, "Report.ps1");
        var south = Path.Combine(Directory.CreateDirectory(Path.Combine(files.Root, "South stations")).FullName, "Report.ps1");
        await File.WriteAllTextAsync(north, "# north", token);
        await File.WriteAllTextAsync(south, "# south", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 800;
        await owner.OpenFolderAsync(files.Root, token);
        await owner.OpenDocumentFromPathAsync(south, token);
        var draft = owner.SelectedDocument!;
        draft.Text = "# south unsaved draft";
        Assert.True(owner.TryToggleDocumentPin(draft));
        await owner.OpenDocumentFromPathAsync(north, token);
        var active = owner.SelectedDocument!;
        for (var i = 0; i < 20; i++) owner.NewDocumentCommand.Execute(null);
        owner.SelectedDocument = active;
        var tabs = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window);
        Assert.True(tabs.FocusActiveEditor());

        var overflow = UiTestHost.FindRequiredDescendant<Button>(window, "DocumentTabOverflow");
        await UiTestHost.WaitForAsync(() => overflow.IsEffectivelyVisible);
        var at = overflow.TranslatePoint(new Point(overflow.Bounds.Width / 2, overflow.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.Any(dialog => dialog.IsVisible && dialog.Title == "Open Documents"));
        var picker = Assert.Single(window.OwnedWindows, dialog => dialog.IsVisible && dialog.Title == "Open Documents");
        var query = picker.FindControl<TextBox>("OpenDocumentsQuery")!;
        var rows = picker.FindControl<ListBox>("OpenDocumentsResults")!;
        Assert.Same(active, owner.SelectedDocument);
        Assert.Equal(owner.Documents.Count, rows.ItemCount);
        await UiTestHost.WaitForAsync(() => query.IsFocused && rows.GetVisualDescendants().OfType<ListBoxItem>().Any());
        Assert.InRange(rows.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 12);
        picker.KeyTextInput("report.ps1");
        await UiTestHost.WaitForAsync(() => rows.ItemCount == 2);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(picker, "open-documents-duplicate-paths.png", shell.ContentRoot)));
        picker.KeyTextInput(" south unsaved");
        await UiTestHost.WaitForAsync(() => rows.ItemCount == 1);
        Press(picker, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !picker.IsVisible && ReferenceEquals(draft, owner.SelectedDocument) && tabs.ActiveEditorHasFocus());
        Assert.Equal("# south unsaved draft", draft.Text);
        Assert.Equal("# south", await File.ReadAllTextAsync(south, token));
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, item => item.HasCommandText);

        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(active, owner.SelectedDocument) && tabs.ActiveEditorHasFocus());
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(draft, owner.SelectedDocument));
    }

    [AvaloniaFact]
    public async Task KeyboardEscapeRestoresCommandFocusAndClosedTargetsCannotBeReopened()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var closed = owner.SelectedDocument!;
        owner.NewDocumentCommand.Execute(null);
        var active = owner.SelectedDocument!;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        command.Text = "Get-Location # keep the command draft";
        command.CaretIndex = 4;

        var picker = await OpenWithKeyboardAsync();
        var rows = picker.FindControl<ListBox>("OpenDocumentsResults")!;
        Assert.Same(active, Assert.IsType<OpenDocumentsViewModel.Row>(rows.SelectedItem).Document);
        Press(picker, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(closed, Assert.IsType<OpenDocumentsViewModel.Row>(rows.SelectedItem).Document);
        Assert.Same(active, owner.SelectedDocument);
        Press(picker, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !picker.IsVisible && command.IsFocused);
        Assert.Equal(4, command.CaretIndex);
        Assert.Equal("Get-Location # keep the command draft", command.Text);

        picker = await OpenWithKeyboardAsync();
        Press(picker, Key.Down, PhysicalKey.ArrowDown);
        await owner.CloseDocumentCommand.ExecuteAsync(closed);
        Assert.DoesNotContain(closed, owner.Documents);
        Press(picker, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !picker.IsVisible && command.IsFocused);
        Assert.Same(active, Assert.Single(owner.Documents));
        Assert.Same(active, owner.SelectedDocument);
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
        Assert.Same(active, owner.SelectedDocument);

        async Task<OpenDocumentsWindow> OpenWithKeyboardAsync()
        {
            Press(window, Key.O, PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<OpenDocumentsWindow>().Any(dialog => dialog.IsVisible));
            var opened = Assert.Single(window.OwnedWindows.OfType<OpenDocumentsWindow>(), dialog => dialog.IsVisible);
            await UiTestHost.WaitForAsync(() => opened.FindControl<TextBox>("OpenDocumentsQuery")!.IsFocused);
            return opened;
        }
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }
}
