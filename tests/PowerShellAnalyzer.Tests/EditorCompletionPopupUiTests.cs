using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCompletionPopupUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FitsTheEditorViewportAtBothFullAndCompactWidths(bool viewportFits)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = viewportFits ? 1080 : window.MinWidth;
        window.Height = 840;
        window.SetSidebarPaneWidth(220);
        window.SetInspectorPaneWidth(240);
        var inspector = window.FindControl<Control>("InspectorPane")!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        var textView = editor.TextArea.TextView;
        var document = Assert.Single(vm.Documents);
        var prefix = "'" + new string('x', 51) + "'; [string]::";
        const string member = "IsNullOr";
        const string suffix = " # keep";
        var draft = prefix + member + suffix;
        document.Text = draft;
        Assert.True(view.FocusEditor());
        editor.CaretOffset = prefix.Length + member.Length;
        await UiTestHost.WaitForAsync(() => inspector.IsEffectivelyVisible &&
            textView.Bounds.Width > 0 && (textView.Bounds.Width >= 328) == viewportFits);

        var caretX = textView.GetVisualPosition(editor.TextArea.Caret.Position, VisualYPosition.LineBottom).X -
            textView.ScrollOffset.X;
        Assert.True(caretX + 320 > textView.Bounds.Width, "The fixture must require a horizontal adjustment.");

        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen &&
            window.GetVisualDescendants().OfType<CompletionCandidateDetails>().Any(details => details.Bounds.Height > 0));
        var list = UiTestHost.FindRequiredDescendant<CompletionList>(window);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Equal(2, view.VisibleCompletionItems.Count);
        Assert.True(view.IsEditorFocused);
        var selected = list.SelectedItem;

        var viewport = BoundsInWindow(textView);
        var popup = PopupBounds();
        var expectedWidth = CompletionPopupPlacement.EditorWidth(viewport.Width);
        Assert.InRange(popup.Width, expectedWidth - 2, expectedWidth);
        Assert.InRange(popup.Left, 0, window.ClientSize.Width - popup.Width + 1);
        if (viewportFits)
        {
            AssertInsideViewport(popup, viewport);
            window.SetInspectorPaneWidth(265);
            await UiTestHost.WaitForAsync(() => textView.Bounds.Width < viewport.Width && PopupBounds().Left < popup.Left);
            AssertInsideViewport(PopupBounds(), BoundsInWindow(textView));
            Assert.Same(selected, list.SelectedItem);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
                "editor-completion-beside-inspector.png", shell.ContentRoot)));
        }
        else
        {
            Assert.True(expectedWidth < CompletionPopupPlacement.PreferredWidth, "The fixture must exercise the compact list.");
            AssertInsideViewport(popup, viewport);
        }

        var candidate = view.VisibleCompletionItems[0];
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(prefix + candidate + suffix, document.Text);
        Assert.True(view.IsEditorFocused);
        Assert.False(view.IsCompletionWindowOpen);

        Rect BoundsInWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        Rect PopupBounds() => BoundsInWindow(list).Union(BoundsInWindow(details));
        static void AssertInsideViewport(Rect popupBounds, Rect viewBounds) =>
            Assert.True(popupBounds.Left >= viewBounds.Left && popupBounds.Right <= viewBounds.Right - 2,
                $"Popup {popupBounds} extends beyond editor viewport {viewBounds}.");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShiftHomeAndEndSelectTextInsteadOfMovingTheCompletionHighlight(bool end)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        const string prefix = "[string]::IsNullOr";
        const string suffix = " | Out-String";
        const string draft = prefix + suffix;
        document.Text = draft;
        document.CaretOffset = prefix.Length;
        Assert.True(editorView.FocusEditor());

        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen && editorView.VisibleCompletionItems.Count == 2);
        try
        {
            window.KeyPress(end ? Key.End : Key.Home, RawInputModifiers.Shift,
                end ? PhysicalKey.End : PhysicalKey.Home, null);

            Assert.Equal(end ? suffix : prefix, editor.SelectedText);
            Assert.Equal(end ? draft.Length : 0, editor.CaretOffset);
            Assert.Equal(draft, document.Text);
            Assert.False(editorView.IsCompletionWindowOpen);
            Assert.True(editorView.IsEditorFocused);
        }
        finally
        {
            if (editorView.IsCompletionWindowOpen)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
        }
    }

    [AvaloniaFact]
    public async Task WorkbenchContextCanRetireAnOpenEditorPopupWithoutEditingTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        const string draft = "[string]::IsNullOr | Out-String";
        document.Text = draft;
        document.CaretOffset = "[string]::IsNullOr".Length;
        Assert.True(editorView.FocusEditor());
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen && editorView.VisibleCompletionItems.Count == 2);
        var completion = UiTestHost.FindRequiredDescendant<CompletionList>(window);
        var retiredCandidate = completion.SelectedItem;
        var replace = new AnchorSegment(editor.Document, "[string]::".Length, "IsNullOr".Length);

        Assert.Null(Record.Exception(() => window.DataContext = null));
        Assert.False(editorView.IsCompletionWindowOpen);
        completion.RequestInsertion(EventArgs.Empty);
        retiredCandidate.Complete(editor.TextArea, replace, EventArgs.Empty);
        Assert.Equal(draft, document.Text);
        Assert.Equal(draft, editor.Text);
        await UiTestHost.WaitForAsync(() => !window.GetVisualDescendants().Contains(completion));
    }

    [AvaloniaFact]
    public async Task ReturningToAnIdenticalDraftDoesNotReviveItsRetiredCompletion()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var first = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace;
        Assert.NotSame(first, second);
        vm.SelectedRunspace = first;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        var document = Assert.Single(vm.Documents);
        const string draft = "[string]::IsNullOr | Out-String";
        document.Text = draft;
        document.CaretOffset = "[string]::IsNullOr".Length;
        Assert.True(view.FocusEditor());
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Count == 2);
        var completion = UiTestHost.FindRequiredDescendant<CompletionList>(window);
        var candidate = completion.SelectedItem;
        var replace = new AnchorSegment(editor.Document, "[string]::".Length, "IsNullOr".Length);

        vm.SelectedRunspace = second;
        vm.SelectedRunspace = first;
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Equal("[string]::IsNullOr".Length, editor.CaretOffset);
        candidate.Complete(editor.TextArea, replace, EventArgs.Empty);

        Assert.Equal(draft, document.Text);
        Assert.Equal(draft, editor.Text);
    }

    [AvaloniaFact]
    public async Task SelectedEditorCandidateShowsDetailsAndInsertsNativeTextAtTheCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 720;
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        const string prefix = "'unchanged'\n[string]::";
        const string suffix = " | Out-String";
        const string draft = prefix + "IsNullOr" + suffix;
        document.Text = draft;
        document.CaretOffset = (prefix + "IsNullOr").Length;
        editorView.FocusEditor();

        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));

        var list = UiTestHost.FindRequiredDescendant<CompletionList>(shell.Window);
        var row = UiTestHost.FindRequiredDescendant<CompletionCandidateRow>(list);
        Assert.Equal("Method", row.FindControl<TextBlock>("CandidateKind")!.Text);
        Assert.NotNull(row.FindControl<PathIcon>("CandidateIcon")!.Data);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window);
        var detailText = details.FindControl<TextBlock>("CandidateDetails")!;
        Assert.Contains("IsNullOrEmpty", detailText.Text);
        Assert.InRange(details.Bounds.Width, 1, 320);
        Assert.InRange(details.Bounds.Height, 1, 64);

        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.Contains("IsNullOrWhiteSpace", detailText.Text);
        Assert.DoesNotContain("IsNullOrEmpty", detailText.Text);
        Assert.Equal(draft, document.Text);
        Assert.True(editorView.IsEditorFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-intellisense-details.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        const string insertion = "IsNullOrWhiteSpace(";
        Assert.Equal(prefix + insertion + suffix, document.Text);
        Assert.Equal((prefix + insertion).Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants(), visual => visual is CompletionCandidateDetails);
    }
}
