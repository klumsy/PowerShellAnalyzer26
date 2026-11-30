using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceNavigationHistoryUiTests
{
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
