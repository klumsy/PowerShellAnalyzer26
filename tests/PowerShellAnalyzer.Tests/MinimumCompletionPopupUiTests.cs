using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class MinimumCompletionPopupUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RightEdgeKeepsNativeRowsAndDetailsReachableAtMinimumSize(bool inEditor)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await shell.ViewModel.TogglePropertyPaneCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(window.MinWidth, window.MinHeight));

        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var prefix = "'" + new string('x', inEditor ? 25 : 28) + "'; [string]::";
        const string suffix = " # keep";
        var draft = prefix + "Co" + suffix;
        var caret = prefix.Length + 2;
        var native = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        Assert.True(native.Count >= 4);
        var leadingLines = inEditor ? string.Concat(Enumerable.Repeat("# padding\n", 10)) : string.Empty;

        if (inEditor)
        {
            document.Text = leadingLines + draft;
            Assert.True(editorView.FocusEditor());
            // Going through the document view model centers the caret as a reveal.
            editor.CaretOffset = leadingLines.Length + caret;
        }
        else
        {
            Assert.True(command.Focus());
            command.Text = draft;
            command.CaretIndex = caret;
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        Assert.InRange(CaretInWindow().X, window.ClientSize.Width - 300, window.ClientSize.Width - 1);
        if (inEditor)
        {
            Assert.InRange(CaretInWindow().Y, window.ClientSize.Height - 110, window.ClientSize.Height - 1);
        }
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => (inEditor ? editorView.IsCompletionWindowOpen : popup.IsOpen) &&
            window.GetVisualDescendants().OfType<CompletionCandidateDetails>().Any(details => details.Bounds.Height > 0));

        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        var detailText = details.FindControl<TextBlock>("CandidateDetails")!;
        var scroller = details.FindControl<ScrollViewer>("DetailsScroller")!;
        var list = inEditor ? (Control)UiTestHost.FindRequiredDescendant<CompletionList>(window)
            : UiTestHost.FindRequiredDescendant<ListBox>(popup.Child!, "SuggestionList");
        Assert.Equal(native.Select(item => item.CompletionText), inEditor ? editorView.VisibleCompletionItems :
            runspace.CommandSuggestions.Select(item => item.CompletionText));
        Assert.Contains(native[0].ListItemText.TrimEnd('('), detailText.Text);

        var screenshot = $"minimum-{(inEditor ? "editor" : "repl")}-completion.png";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, screenshot, shell.ContentRoot)));
        var listBounds = BoundsInWindow(list);
        var detailsBounds = BoundsInWindow(details);
        var caretTop = CaretInWindow(VisualYPosition.TextTop);
        var detailsScroll = scroller.Extent.Height > scroller.Viewport.Height;
        var originalDetails = details.DataContext;
        Assert.Equal(0, scroller.Offset.Y);
        PageDetails(down: true);
        Assert.True(inEditor ? editorView.IsCompletionWindowOpen : popup.IsOpen);
        Assert.InRange(scroller.Offset.Y, 1, scroller.Extent.Height - scroller.Viewport.Height);
        Assert.Same(originalDetails, details.DataContext);
        Assert.Equal(leadingLines + draft, inEditor ? document.Text : command.Text);
        Assert.Equal(leadingLines.Length + caret, inEditor ? editor.CaretOffset : command.CaretIndex);
        Assert.True(inEditor ? editorView.IsEditorFocused : command.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            $"minimum-{(inEditor ? "editor" : "repl")}-completion-details-paged.png", shell.ContentRoot)));

        var lastOffset = scroller.Extent.Height - scroller.Viewport.Height;
        for (var i = 0; i < 12; i++)
        {
            PageDetails(down: true);
        }
        Assert.Equal(lastOffset, scroller.Offset.Y);
        Assert.Same(originalDetails, details.DataContext);
        Assert.Equal(listBounds, BoundsInWindow(list));
        for (var i = 0; i < 12; i++)
        {
            PageDetails(down: false);
        }
        Assert.Equal(0, scroller.Offset.Y);
        PageDetails(down: true);
        Assert.True(scroller.Offset.Y > 0);

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.Contains(native[1].ListItemText.TrimEnd('('), detailText.Text);
        Assert.Equal(0, scroller.Offset.Y);
        Assert.True(inEditor ? editorView.IsEditorFocused : command.IsFocused);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(leadingLines + prefix + native[1].CompletionText + suffix, inEditor ? document.Text : command.Text);
        Assert.Equal(leadingLines.Length + prefix.Length + native[1].CompletionText.Length,
            inEditor ? editor.CaretOffset : command.CaretIndex);
        Assert.False(inEditor ? editorView.IsCompletionWindowOpen : popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        AssertFits("candidate list", listBounds);
        AssertFits("candidate details", detailsBounds);
        Assert.True(detailsScroll);
        Assert.True(listBounds.Bottom <= detailsBounds.Y + 1, $"List {listBounds} overlaps details {detailsBounds}.");
        if (inEditor)
        {
            Assert.True(detailsBounds.Bottom <= caretTop.Y + 1,
                $"Popup at {listBounds.Union(detailsBounds)} covers the caret line starting at {caretTop}.");
        }

        void PageDetails(bool down)
        {
            var key = down ? Key.PageDown : Key.PageUp;
            var physicalKey = down ? PhysicalKey.PageDown : PhysicalKey.PageUp;
            window.KeyPress(key, RawInputModifiers.Alt, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.Alt, physicalKey, null);
        }

        Point CaretInWindow(VisualYPosition y = VisualYPosition.TextBottom)
        {
            if (inEditor)
            {
                var textView = editor.TextArea.TextView;
                var point = textView.GetVisualPosition(editor.TextArea.Caret.Position, y) - textView.ScrollOffset;
                return textView.TranslatePoint(point, window) ?? default;
            }
            var presenter = command.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
            return presenter?.TranslatePoint(presenter.TextLayout.HitTestTextPosition(command.CaretIndex).TopLeft, window) ?? default;
        }

        Rect BoundsInWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

        void AssertFits(string description, Rect bounds)
        {
            Assert.True(bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= -1 && bounds.Top >= -1 &&
                bounds.Right <= window.ClientSize.Width + 1 && bounds.Bottom <= window.ClientSize.Height + 1,
                $"{description} at {bounds} exceeds client {window.ClientSize}; caret {caretTop}.");
        }
    }
}
