using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class LocalVariableRenameUiTests
{
    private const string Sample = """
        function Show-Route {
            $displayArgs = @{ InputObject = 'Route: Pacific Northwest' }
            "Preparing ${displayArgs} for dispatch"
            Write-Output @displayArgs  # $displayArgs is a local splat
        }
        function Get-RegionalLabel {
            $displayArgs = 'Regional operations'
            $displayArgs
        }
        """;

    [AvaloniaFact]
    public async Task UntitledDraftOffersFullWidthPreviewAndOneUndoableEdit()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var draft = shell.ViewModel.SelectedDocument!;
        Assert.Null(draft.SourcePath);
        draft.Text = Sample;
        var dialog = await ReviewAsync(shell.Window);
        var model = Assert.IsType<WorkspaceReplaceViewModel>(dialog.DataContext);
        Assert.Equal("Rename Local Variable", dialog.Title);
        var file = Assert.Single(model.Files);
        Assert.False(file.CanExclude);
        Assert.Equal(3, file.Count);
        Assert.DoesNotContain(file.Lines, line => line.Before.Contains("Regional operations", StringComparison.Ordinal));
        var preview = dialog.FindControl<ListBox>("WorkspaceReplacePreview")!;
        await UiTestHost.WaitForAsync(() => preview.Bounds.Width > 0.9 * dialog.Bounds.Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "local-variable-rename-preview.png", shell.ContentRoot)));
        Assert.Equal(Sample, draft.Text);
        Click(dialog, "ApplyWorkspaceReplaceButton");
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && shell.ViewModel.HasWorkspaceReplacementUndo);

        var expected = Sample.Replace("$displayArgs = @", "$reportArgs = @", StringComparison.Ordinal)
            .Replace("${displayArgs}", "${reportArgs}", StringComparison.Ordinal)
            .Replace("@displayArgs", "@reportArgs", StringComparison.Ordinal);
        Assert.Equal(expected, draft.Text);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        var undo = shell.Window.FindControl<MenuItem>("UndoWorkspaceReplaceMenuItem")!;
        Assert.Equal("Undo Rename Local Variable", undo.Header);
        undo.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(Sample, draft.Text);
        Assert.True(draft.IsDirty);
    }

    [AvaloniaFact]
    public async Task ChangedDraftIsNotOverwrittenByOldPreview()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var draft = shell.ViewModel.SelectedDocument!;
        draft.Text = Sample;
        var dialog = await ReviewAsync(shell.Window);
        var model = Assert.IsType<WorkspaceReplaceViewModel>(dialog.DataContext);
        draft.Text = Sample + "\n# later draft";
        Click(dialog, "ApplyWorkspaceReplaceButton");
        await UiTestHost.WaitForAsync(() => model.Status.Contains("Nothing was renamed", StringComparison.Ordinal));
        Assert.Equal(Sample + "\n# later draft", draft.Text);
        Assert.True(dialog.IsVisible);
        Assert.False(shell.ViewModel.HasWorkspaceReplacementUndo);
        dialog.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContextMenuRenamesSavedSourceWithoutWritingAndEditorUndoRestoresIt(bool interpolation)
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(root.FullName, "Route.ps1");
            await File.WriteAllTextAsync(path, Sample, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            await shell.ViewModel.OpenDocumentFromPathAsync(path, token);
            var draft = shell.ViewModel.SelectedDocument!;
            var owner = shell.Window;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(owner, "Editor");
            var view = editor.TextArea.TextView;
            await UiTestHost.WaitForAsync(() => editor.Text == Sample && view.VisualLinesValid);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = interpolation
                ? Sample.IndexOf("${displayArgs}", StringComparison.Ordinal) + 3
                : Sample.IndexOf("$displayArgs", StringComparison.Ordinal) + 2;
            if (interpolation)
            {
                owner.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
                owner.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
            }
            else
            {
                bool? pressHandled = null;
                editor.TextArea.AddHandler(InputElement.KeyDownEvent, (_, args) =>
                {
                    if (args.Key == Key.Apps) pressHandled = args.Handled;
                }, RoutingStrategies.Tunnel, handledEventsToo: true);
                owner.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
                Assert.False(pressHandled);
                owner.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            }
            await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Rename Local Variable...")));
            var actions = view.ContextMenu!.Items.OfType<MenuItem>().ToArray();
            if (interpolation)
            {
                Assert.Contains(actions, item => Equals(item.Header, "Go to Definition"));
                Assert.DoesNotContain(actions, item => Equals(item.Header, "Break on Variable Write"));
            }
            var rename = Assert.Single(actions, item => Equals(item.Header, "Rename Local Variable..."));
            rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            view.ContextMenu?.Close();

            var dialog = await FillReviewAsync(owner);
            Click(dialog, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && draft.IsDirty && editor.Text.Contains("$reportArgs ="));
            Assert.Equal(Sample, await File.ReadAllTextAsync(path, token));
            Assert.True(editor.Undo());
            Assert.Equal(Sample, draft.Text);
            Assert.False(draft.IsDirty);
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<WorkspaceReplaceWindow> ReviewAsync(Window owner)
    {
        Assert.True(owner.FindControl<DocumentAreaView>("DocumentArea")!.FocusActiveEditor());
        UiTestHost.FindRequiredDescendant<TextEditor>(owner, "Editor").CaretOffset = Sample.IndexOf("$displayArgs", StringComparison.Ordinal) + 2;
        owner.FindControl<MenuItem>("RenameLocalVariableMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return await FillReviewAsync(owner);
    }

    private static async Task<WorkspaceReplaceWindow> FillReviewAsync(Window owner)
    {
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<WorkspaceReplaceWindow>().Any());
        var dialog = Assert.Single(owner.OwnedWindows.OfType<WorkspaceReplaceWindow>());
        dialog.FindControl<TextBox>("RenameSymbolInput")!.Text = "reportArgs";
        Click(dialog, "ReviewWorkspaceRenameButton");
        await UiTestHost.WaitForAsync(() => ((WorkspaceReplaceViewModel)dialog.DataContext!).CanApply);
        return dialog;
    }

    private static void Click(Window owner, string name) =>
        owner.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
