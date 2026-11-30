using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorFindNavigationUiTests
{
    private const string SearchSource = "# Needle\n# needle\n# NEEDLE";

    [AvaloniaFact]
    public async Task FindBoxEnterAndShiftEnterWrapWithoutTakingFocusAndEscapeReturnsToEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(window.MinWidth, window.MinHeight));
        var view = await SeedAsync(shell, Assert.Single(shell.ViewModel.Documents), SearchSource);
        var editor = Find<TextEditor>(view, "Editor");
        var find = Find<TextBox>(view, "FindTextBox");
        var panel = Find<Border>(view, "FindReplacePanel");

        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => panel.IsVisible && find.IsFocused && find.Bounds.Width > 0);
        window.KeyTextInput("needle");

        Navigate(RawInputModifiers.None, 2, "Needle");
        Navigate(RawInputModifiers.None, 11, "needle");
        if (Environment.GetEnvironmentVariable("PSA_FIND_NAVIGATION_SCREENSHOT") is { Length: > 0 } screenshotPath)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            using var frame = await Dispatcher.UIThread.InvokeAsync(() => window.CaptureRenderedFrame());
            Assert.NotNull(frame);
            frame.Save(screenshotPath, PngBitmapEncoderOptions.Default);
        }

        Navigate(RawInputModifiers.None, 20, "NEEDLE");
        Navigate(RawInputModifiers.None, 2, "Needle");
        Navigate(RawInputModifiers.Shift, 20, "NEEDLE");
        Navigate(RawInputModifiers.Shift, 11, "needle");

        var screenshot = await UiTestHost.CaptureAsync(window, "editor-find-navigation-compact.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshot));
        var bounds = new Control[]
        {
            find, Find<Button>(view, "FindPreviousButton"), Find<Button>(view, "FindNextButton"),
            Find<TextBlock>(view, "FindStatusText"), Find<Button>(view, "CloseFindReplaceButton")
        }.Select(control => new Rect(control.TranslatePoint(default, panel)!.Value, control.Bounds.Size)).ToArray();
        Assert.True(bounds[0].Width >= 100, $"Find field is only {bounds[0].Width} DIP after the match.");
        Assert.All(bounds, rect => Assert.True(new Rect(panel.Bounds.Size).Contains(rect), $"{rect} exceeds the Find bar."));
        for (var index = 1; index < bounds.Length; index++)
        {
            Assert.True(bounds[index - 1].Right < bounds[index].Left, $"{bounds[index - 1]} overlaps {bounds[index]}.");
        }
        Assert.True(find.IsFocused);

        Press(window, Key.Escape, PhysicalKey.Escape);
        AssertClosedWithEditorFocus(view);
        AssertMatch(editor, 11, "needle");
        Assert.Equal(SearchSource, editor.Text);

        void Navigate(RawInputModifiers modifiers, int offset, string expected)
        {
            Press(window, Key.Enter, PhysicalKey.Enter, modifiers);
            AssertMatch(editor, offset, expected);
            Assert.True(panel.IsVisible);
            Assert.True(find.IsFocused);
            Assert.Equal("needle", find.Text);
        }
    }

    [AvaloniaFact]
    public async Task F3OpensAnEmptyFindBarThenRepeatsInBothDirectionsWithoutReopeningIt()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var view = await SeedAsync(shell, Assert.Single(shell.ViewModel.Documents), SearchSource);
        var editor = Find<TextEditor>(view, "Editor");
        var find = Find<TextBox>(view, "FindTextBox");
        var panel = Find<Border>(view, "FindReplacePanel");
        Assert.False(panel.IsVisible);

        Press(window, Key.F3, PhysicalKey.F3);
        Assert.True(panel.IsVisible, "F3 did not open Find for a tab without a query.");
        await UiTestHost.WaitForAsync(() => find.IsFocused);
        Assert.True(string.IsNullOrEmpty(find.Text));
        Assert.Equal(0, editor.SelectionLength);
        window.KeyTextInput("needle");
        Press(window, Key.Escape, PhysicalKey.Escape);
        AssertClosedWithEditorFocus(view);

        Navigate(RawInputModifiers.None, 2, "Needle");
        Navigate(RawInputModifiers.None, 11, "needle");
        Navigate(RawInputModifiers.None, 20, "NEEDLE");
        Navigate(RawInputModifiers.None, 2, "Needle");
        Navigate(RawInputModifiers.Shift, 20, "NEEDLE");
        Navigate(RawInputModifiers.Shift, 11, "needle");
        Assert.Equal(SearchSource, editor.Text);

        void Navigate(RawInputModifiers modifiers, int offset, string expected)
        {
            Press(window, Key.F3, PhysicalKey.F3, modifiers);
            AssertMatch(editor, offset, expected);
            AssertClosedWithEditorFocus(view);
        }
    }

    [AvaloniaFact]
    public async Task SearchMenuShowsBothGesturesAndInvokesNextAndPrevious()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var view = await SeedAsync(shell, Assert.Single(shell.ViewModel.Documents), SearchSource);
        var editor = Find<TextEditor>(view, "Editor");
        var find = Find<TextBox>(view, "FindTextBox");
        var panel = Find<Border>(view, "FindReplacePanel");
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => find.IsFocused);
        window.KeyTextInput("needle");
        Press(window, Key.Escape, PhysicalKey.Escape);
        AssertClosedWithEditorFocus(view);

        var search = Assert.IsType<MenuItem>(window.FindControl<MenuItem>("WorkbenchSearchMenu"));
        await InvokeAsync("FindNextInEditorMenuItem", "Find Next", KeyModifiers.None, 2, "Needle");
        await InvokeAsync("FindPreviousInEditorMenuItem", "Find Previous", KeyModifiers.Shift, 20, "NEEDLE");
        Assert.Equal(SearchSource, editor.Text);

        async Task InvokeAsync(string name, string label, KeyModifiers modifiers, int offset, string expected)
        {
            var item = Assert.Single(search.Items.OfType<MenuItem>(), item => item.Name == name);
            Assert.Equal(label, item.Header);
            var gesture = Assert.IsType<KeyGesture>(item.InputGesture);
            Assert.Equal((Key.F3, modifiers), (gesture.Key, gesture.KeyModifiers));
            Click(window, search);
            await UiTestHost.WaitForAsync(() => search.IsSubMenuOpen && item.Bounds.Width > 0 && TopLevel.GetTopLevel(item) is not null);
            Click(TopLevel.GetTopLevel(item)!, item);
            await UiTestHost.WaitForAsync(() => !search.IsSubMenuOpen);
            AssertMatch(editor, offset, expected);
            Assert.False(panel.IsVisible);
        }
    }

    [AvaloniaFact]
    public async Task SwitchingTabsRestoresOnlyTheirOwnQueryAndReplaceDraftAndRoutesRepeatToTheActiveEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var first = Assert.Single(shell.ViewModel.Documents);
        const string firstSource = "# alpha then beta\n# alpha";
        const string secondSource = "# alpha then beta\n# beta";
        var firstView = await SeedAsync(shell, first, firstSource);
        var firstRevision = first.TextRevision;
        await EnterDraftAsync(firstView, "alpha", "first draft");

        shell.ViewModel.NewDocumentCommand.Execute(null);
        var second = Assert.IsType<DocumentTabViewModel>(shell.ViewModel.SelectedDocument);
        Assert.NotSame(first, second);
        var secondView = await SeedAsync(shell, second, secondSource);
        var secondRevision = second.TextRevision;
        Assert.False(Find<Border>(secondView, "FindReplacePanel").IsVisible);
        Press(window, Key.F3, PhysicalKey.F3);
        Assert.True(Find<Border>(secondView, "FindReplacePanel").IsVisible,
            "A new tab must not repeat the previous tab's query.");
        await EnterDraftAsync(secondView, "beta", "second draft");

        await SwitchAndRepeatAsync(first, "alpha", "first draft", 2);
        await SwitchAndRepeatAsync(second, "beta", "second draft", 13);
        Assert.Equal((firstSource, firstRevision), (first.Text, first.TextRevision));
        Assert.Equal((secondSource, secondRevision), (second.Text, second.TextRevision));

        async Task EnterDraftAsync(DocumentEditorView view, string query, string draft)
        {
            var (find, replace) = await OpenReplaceAsync(view);
            Assert.True(string.IsNullOrEmpty(find.Text));
            Assert.True(string.IsNullOrEmpty(replace.Text));
            window.KeyTextInput(query);
            Assert.True(replace.Focus());
            window.KeyTextInput(draft);
            Assert.Equal(query, find.Text);
            Assert.Equal(draft, replace.Text);
        }

        async Task SwitchAndRepeatAsync(DocumentTabViewModel document, string query, string draft, int offset)
        {
            var tabs = Find<TabControl>(window, "DocumentTabs");
            var tab = Assert.Single(tabs.GetVisualDescendants().OfType<TabItem>(), tab => ReferenceEquals(tab.DataContext, document));
            Click(window, Find<Control>(tab, "DocumentTabTitle"));
            Assert.Same(document, shell.ViewModel.SelectedDocument);
            var view = await GetEditorViewAsync(window, document);
            var editor = Find<TextEditor>(view, "Editor");
            Assert.False(Find<Border>(view, "FindReplacePanel").IsVisible);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = 0;

            Press(window, Key.F3, PhysicalKey.F3);
            AssertMatch(editor, offset, query);
            AssertClosedWithEditorFocus(view);
            var (find, replace) = await OpenReplaceAsync(view);
            Assert.Equal(query, find.Text);
            Assert.Equal(draft, replace.Text);
        }

        async Task<(TextBox Find, TextBox Replace)> OpenReplaceAsync(DocumentEditorView view)
        {
            Press(window, Key.H, PhysicalKey.H, RawInputModifiers.Control);
            var find = Find<TextBox>(view, "FindTextBox");
            var replace = Find<TextBox>(view, "ReplaceTextBox");
            await UiTestHost.WaitForAsync(() => find.IsFocused && replace.IsEffectivelyVisible);
            return (find, replace);
        }
    }

    private static async Task<DocumentEditorView> SeedAsync(UiShellHandle shell, DocumentTabViewModel document, string source)
    {
        document.Text = source;
        var view = await GetEditorViewAsync(shell.Window, document);
        var editor = Find<TextEditor>(view, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = 0;
        return view;
    }

    private static async Task<DocumentEditorView> GetEditorViewAsync(Window window, DocumentTabViewModel document)
    {
        DocumentEditorView? view = null;
        await UiTestHost.WaitForAsync(() => (view = window.GetVisualDescendants().OfType<DocumentEditorView>()
            .SingleOrDefault(editor => editor.IsEffectivelyVisible && ReferenceEquals(editor.DataContext, document))) is not null);
        return view!;
    }

    private static T Find<T>(Visual root, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(root, name);

    private static void AssertMatch(TextEditor editor, int offset, string expected) =>
        Assert.Equal((offset, expected.Length, expected), (editor.SelectionStart, editor.SelectionLength, editor.SelectedText));

    private static void AssertClosedWithEditorFocus(DocumentEditorView view)
    {
        Assert.False(Find<Border>(view, "FindReplacePanel").IsVisible);
        Assert.True(Find<TextEditor>(view, "Editor").TextArea.IsFocused);
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private static void Click(TopLevel topLevel, Control control)
    {
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var point = control.TranslatePoint(center, topLevel)!.Value;
        topLevel.MouseMove(point);
        topLevel.MouseDown(point, MouseButton.Left);
        topLevel.MouseUp(point, MouseButton.Left);
    }
}
