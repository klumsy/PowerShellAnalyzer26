using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceNavigationHistoryUiTests
{
    [Fact]
    public void GroupedEditorEditsPreferTheChangedRangeNearTheCaretOverLaterMirrors()
    {
        // The active field at 37-43 moves one character when the header mirror grows.
        // The last edit in the transaction is a second mirror farther down the file.
        SourceTextEdit[] edits = [new(37, "Relay", "Harbor"), new(0, "RELAY", "HARBOR"), new(70, "Relay", "Harbor")];
        Assert.Equal(44, MainWindowViewModel.FindEditorEditOffset(edits, 44, 100));
        Assert.Equal(44, MainWindowViewModel.FindEditorEditOffset(edits, 45, 100));
        Assert.Equal(12, MainWindowViewModel.FindEditorEditOffset([new(12, "old field", "")], 25, 100));
    }

    [AvaloniaFact]
    public async Task LastEditFollowsTheDraftAcrossTabsAndLeavesARegularBackLocation()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        owner.AutoParse = false;
        var first = owner.SelectedDocument!;
        first.Text = "# Relay readiness\n$station = 'Harbor'\nGet-Process";
        var edit = first.Text.IndexOf("Harbor", StringComparison.Ordinal) + "Harbor".Length;
        var firstEditor = await ActiveEditorAsync(first);
        Assert.False(owner.NavigateToLastEditCommand.CanExecute(null));
        firstEditor.CaretOffset = edit;
        window.KeyTextInput(" Pier");
        await UiTestHost.WaitForAsync(() => first.Text.Contains("Harbor Pier", StringComparison.Ordinal));
        const string heading = "# Updated survey\n";
        first.Text = heading + first.Text;
        var expected = edit + " Pier".Length + heading.Length;

        owner.NewDocumentCommand.Execute(null);
        var second = owner.SelectedDocument!;
        second.Text = "# Another tab\nGet-Date";
        var secondEditor = await ActiveEditorAsync(second);
        secondEditor.CaretOffset = 6;
        var menu = window.FindControl<MenuItem>("NavigateLastEditMenuItem")!;
        Assert.Same(owner.NavigateToLastEditCommand, menu.Command);
        window.FindControl<MenuItem>("CenterMaximizeRunspaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => !secondEditor.IsEffectivelyVisible);
        var commandBox = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FindControl<TextBox>("CommandBox")!;
        Assert.True(commandBox.Focus());
        Press(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Control | RawInputModifiers.Shift);
        await ExpectAsync(first, expected);
        Assert.True(first.IsDirty);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "go-to-last-editor-edit.png", shell.ContentRoot)));

        owner.NavigateSourceBackCommand.Execute(null);
        await ExpectAsync(second, 6);
        Press(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Meta | RawInputModifiers.Shift);
        await ExpectAsync(first, expected);
        Assert.Equal("# Another tab\nGet-Date", second.Text);

        owner.SelectedDocument = second;
        secondEditor = await ActiveEditorAsync(second);
        secondEditor.CaretOffset = second.Text.Length;
        window.KeyTextInput(" -AsUTC");
        await UiTestHost.WaitForAsync(() => second.Text.EndsWith(" -AsUTC", StringComparison.Ordinal));
        owner.Documents.Remove(second);
        owner.SelectedDocument = first;
        Press(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Control | RawInputModifiers.Shift);
        await ExpectAsync(first, expected);
        owner.Documents.Remove(first);
        Assert.False(owner.NavigateToLastEditCommand.CanExecute(null));

        async Task<TextEditor> ActiveEditorAsync(DocumentTabViewModel document)
        {
            DocumentEditorView? editor = null;
            await UiTestHost.WaitForAsync(() => (editor = window.GetVisualDescendants().OfType<DocumentEditorView>().FirstOrDefault(candidate =>
                candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, document))) is not null);
            Assert.True(editor!.FocusEditor());
            return editor.FindControl<TextEditor>("Editor")!;
        }

        Task ExpectAsync(DocumentTabViewModel document, int offset) => UiTestHost.WaitForAsync(() =>
            ReferenceEquals(owner.SelectedDocument, document) && document.CaretOffset == offset &&
            window.GetVisualDescendants().OfType<DocumentEditorView>().Any(view => ReferenceEquals(view.DataContext, document) &&
                view.FindControl<TextEditor>("Editor") is { TextArea.IsFocused: true } editor && editor.CaretOffset == offset));

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task LastEditReturnsToTheOriginalSplitWithoutMovingTheOtherPanesCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1410;
        owner.AutoParse = false;
        var document = owner.SelectedDocument!;
        document.Text = "# First pane\n# Secondary station\nGet-Date";
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        Assert.True(area.SetEditorSplit(true, focusEditor: true));
        await UiTestHost.WaitForAsync(() => Panes().Length == 2 && Panes()[1].TextArea.IsFocused);
        var (primary, secondary) = (Panes()[0], Panes()[1]);
        var offset = document.Text.IndexOf("station", StringComparison.Ordinal) + "station".Length;
        secondary.CaretOffset = offset;
        window.KeyTextInput(" restored");
        var expected = offset + " restored".Length;
        await UiTestHost.WaitForAsync(() => document.Text.Contains("station restored", StringComparison.Ordinal));
        Assert.True(primary.TextArea.Focus());
        primary.CaretOffset = 4;
        await UiTestHost.WaitForAsync(() => document.CaretOffset == 4);
        window.KeyPress(Key.Back, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Backspace, null);
        window.KeyRelease(Key.Back, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Backspace, null);
        await UiTestHost.WaitForAsync(() => secondary.TextArea.IsFocused && secondary.CaretOffset == expected && document.CaretOffset == expected);
        Assert.Equal(4, primary.CaretOffset);

        Assert.True(area.SetEditorSplit(false));
        Assert.True(Panes()[0].TextArea.Focus());
        Panes()[0].CaretOffset = 3;
        owner.NavigateToLastEditCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => Panes() is [var remaining] && remaining.CaretOffset == expected);

        TextEditor[] Panes() => window.GetVisualDescendants().OfType<DocumentEditorView>()
            .Where(view => view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, document)).OrderBy(view => view.IsSecondaryPane)
            .Select(view => view.FindControl<TextEditor>("Editor")!).ToArray();
    }

    [AvaloniaFact]
    public async Task LineNavigationRebasesBothDirectionsAndDiscardsForwardAfterANewJump()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        document.Text = "# alpha\r\n# bravo\r\n# charlie\r\n# delta\r\n# echo\r\n";
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        await UiTestHost.WaitForAsync(() => editor.Text == document.Text);
        Assert.True(view.FocusEditor());
        editor.CaretOffset = 4;
        Assert.False(owner.NavigateSourceBackCommand.CanExecute(null));
        Assert.False(owner.NavigateSourceForwardCommand.CanExecute(null));
        var back = window.FindControl<MenuItem>("NavigateBackMenuItem")!;
        var forward = window.FindControl<MenuItem>("NavigateForwardMenuItem")!;
        Assert.Same(owner.NavigateSourceBackCommand, back.Command);
        Assert.Same(owner.NavigateSourceForwardCommand, forward.Command);

        await GoToLineAsync(2);
        await GoToLineAsync(4);
        Navigate(forward: false);
        await AtLineAsync(2);

        const string inserted = "# heading\r\n";
        editor.Document.Insert(0, inserted);
        await UiTestHost.WaitForAsync(() => document.Text.StartsWith(inserted, StringComparison.Ordinal));
        Navigate(forward: true);
        await AtLineAsync(5);
        Assert.Equal(document.Text.IndexOf("# delta", StringComparison.Ordinal), editor.CaretOffset);

        Navigate(forward: false);
        await AtLineAsync(3);
        Navigate(forward: false);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == inserted.Length + 4 && editor.TextArea.IsFocused);
        Assert.False(owner.NavigateSourceBackCommand.CanExecute(null));
        Assert.True(owner.NavigateSourceForwardCommand.CanExecute(null));

        await GoToLineAsync(6);
        Assert.False(owner.NavigateSourceForwardCommand.CanExecute(null));
        Navigate(forward: false);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == inserted.Length + 4 && editor.TextArea.IsFocused);

        async Task GoToLineAsync(int line)
        {
            Press(Key.G, PhysicalKey.G, RawInputModifiers.Control);
            var box = view.FindControl<TextBox>("GotoLineTextBox")!;
            await UiTestHost.WaitForAsync(() => box.IsFocused);
            box.Text = line.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var go = view.FindControl<Button>("GotoLineButton")!;
            var point = go.TranslatePoint(new Point(go.Bounds.Width / 2, go.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await AtLineAsync(line);
        }

        Task AtLineAsync(int line) => UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused &&
            editor.TextArea.Caret.Line == line && editor.TextArea.Caret.Column == 1);

        void Navigate(bool forward) => Press(Key.OemMinus, PhysicalKey.Minus,
            RawInputModifiers.Control | (forward ? RawInputModifiers.Shift : RawInputModifiers.None));

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTabsPrunesBothDirectionsAndHistoryIsBounded()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var first = owner.SelectedDocument!;
        owner.NewDocumentCommand.Execute(null);
        var middle = owner.SelectedDocument!;
        owner.NewDocumentCommand.Execute(null);
        var last = owner.SelectedDocument!;
        owner.RecordSourceJump(new(first, 0), middle, 0);
        owner.RecordSourceJump(new(middle, 0), last, 0);
        owner.NavigateSourceBackCommand.Execute(null);
        Assert.Same(middle, owner.SelectedDocument);
        Assert.True(owner.NavigateSourceBackCommand.CanExecute(null));
        Assert.True(owner.NavigateSourceForwardCommand.CanExecute(null));
        owner.Documents.Remove(first);
        owner.Documents.Remove(last);
        Assert.False(owner.NavigateSourceBackCommand.CanExecute(null));
        Assert.False(owner.NavigateSourceForwardCommand.CanExecute(null));

        middle.Text = new string('x', 80);
        for (var index = 0; index < 70; index++)
        {
            owner.RecordSourceJump(new(middle, index), middle, index + 1);
        }
        middle.CaretOffset = 70;
        for (var expected = 69; expected >= 6; expected--)
        {
            Assert.True(owner.NavigateSourceBackCommand.CanExecute(null));
            owner.NavigateSourceBackCommand.Execute(null);
            Assert.Equal(expected, middle.CaretOffset);
        }
        Assert.False(owner.NavigateSourceBackCommand.CanExecute(null));
    }
}
