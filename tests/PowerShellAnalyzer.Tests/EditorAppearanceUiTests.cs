using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorAppearanceUiTests
{
    [AvaloniaFact]
    public async Task ApplyUpdatesLiveSplitEditorsAndRestartsWithoutEditingOrRunningSource()
    {
        var profile = Directory.CreateTempSubdirectory("psa-editor-appearance-ui-");
        try
        {
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName))
            {
                var owner = shell.ViewModel;
                var document = owner.SelectedDocument!;
                document.Text = "#region @1\r\nGet-Process | Select-Object -First 2\r\n#endregion";
                var (text, revision, dirty) = (document.Text, document.TextRevision, document.IsDirty);
                shell.Window.FindControl<MenuItem>("SplitEditorMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await UiTestHost.WaitForAsync(() => LiveEditors(shell).Length == 2);
                var editors = LiveEditors(shell);
                editors[0].Select(0, 7);
                editors[1].Select(12, 11);
                var selections = editors.Select(editor => editor.SelectedText).ToArray();
                var buffer = editors[0].Document;

                var dialog = await OpenAsync(shell);
                dialog.FindControl<NumericUpDown>("AppearanceFontSize")!.Value = 18;
                dialog.FindControl<CheckBox>("AppearanceLineNumbers")!.IsChecked = false;
                dialog.FindControl<CheckBox>("AppearanceWordWrap")!.IsChecked = true;
                dialog.FindControl<CheckBox>("AppearanceStickyScopes")!.IsChecked = false;
                await ClickAsync(dialog, "ContrastSyntaxColors");
                var field = dialog.FindControl<TextBox>("AppearanceColor")!;
                Assert.True(field.Focus());
                field.SelectAll();
                dialog.KeyTextInput("#GGG333");
                var apply = dialog.FindControl<Button>("ApplyEditorAppearance")!;
                await UiTestHost.WaitForAsync(() => !apply.IsEnabled);
                field.SelectAll();
                dialog.KeyTextInput("#FFD999");
                await UiTestHost.WaitForAsync(() => apply.IsEnabled);
                var preview = dialog.FindControl<TextEditor>("AppearancePreview")!;
                AssertAppearance(preview);
                Assert.True(preview.IsReadOnly);
                Assert.True(preview.Bounds.Width > 0);
                Assert.Contains(HighlightBrushes(preview, 3), color => color == Color.Parse("#8FD7FF"));
                Assert.All(editors, editor => Assert.Equal(13, editor.FontSize));
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "editor-appearance-preview.png", shell.ContentRoot)));

                await ClickAsync(dialog, "ApplyEditorAppearance");
                await UiTestHost.WaitForAsync(() => !dialog.IsVisible && editors.All(editor => editor.FontSize == 18));
                Assert.All(editors, AssertAppearance);
                Assert.False(owner.EditorAppearance.ShowStickyScopes);
                Assert.All(editors, editor => Assert.Same(buffer, editor.Document));
                Assert.Equal(selections, editors.Select(editor => editor.SelectedText));
                Assert.Equal((text, revision, dirty), (document.Text, document.TextRevision, document.IsDirty));
                Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
                owner.NewDocumentCommand.Execute(null);
                await UiTestHost.WaitForAsync(() => owner.SelectedDocument != document && LiveEditors(shell).Length > 0);
                Assert.All(LiveEditors(shell), AssertAppearance);
            }

            await using var reopened = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            AssertAppearance(Assert.Single(LiveEditors(reopened)));
            Assert.False(reopened.ViewModel.EditorAppearance.ShowStickyScopes);
            var settings = await OpenAsync(reopened);
            await ClickAsync(settings, "ResetEditorAppearance");
            Assert.Equal(13, settings.FindControl<TextEditor>("AppearancePreview")!.FontSize);
            await ClickAsync(settings, "ApplyEditorAppearance");
            await UiTestHost.WaitForAsync(() => !settings.IsVisible && Assert.Single(LiveEditors(reopened)).FontSize == 13);
            Assert.Empty(reopened.ViewModel.EditorAppearance.SyntaxColors);
            Assert.True(reopened.ViewModel.EditorAppearance.ShowStickyScopes);
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task EscapeFromPaletteAppearanceRestoresFocusAndDropsEveryPreviewChange()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var text = Assert.Single(LiveEditors(shell));
        Assert.True(text.TextArea.Focus());
        shell.Window.FindControl<MenuItem>("CommandPaletteMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<CommandPaletteWindow>().Any(w => w.IsVisible));
        var palette = Assert.Single(shell.Window.OwnedWindows.OfType<CommandPaletteWindow>());
        palette.KeyTextInput("editor font size");
        palette.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<EditorAppearanceWindow>().Any(w => w.IsVisible));
        var appearance = Assert.Single(shell.Window.OwnedWindows.OfType<EditorAppearanceWindow>());
        await ClickAsync(appearance, "ContrastSyntaxColors");
        appearance.FindControl<NumericUpDown>("AppearanceFontSize")!.Value = 25;
        appearance.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !appearance.IsVisible && text.TextArea.IsFocused);
        Assert.Equal(EditorAppearance.Default, shell.ViewModel.EditorAppearance);
        Assert.Equal(13, text.FontSize);
    }

    private static void AssertAppearance(TextEditor editor)
    {
        Assert.Equal(18, editor.FontSize);
        Assert.True(editor.WordWrap);
        Assert.False(editor.ShowLineNumbers);
        Assert.Equal(Color.Parse("#FFD999"), ReadColor(editor.SyntaxHighlighting.GetNamedColor("Command")));
    }

    private static IEnumerable<Color> HighlightBrushes(TextEditor editor, int lineNumber)
    {
        var engine = new HighlightingEngine(editor.SyntaxHighlighting.MainRuleSet);
        var line = engine.HighlightLine(editor.Document, editor.Document.GetLineByNumber(lineNumber));
        return line.Sections.Select(section => ReadColor(section.Color));
    }

    private static Color ReadColor(HighlightingColor color) => ((ISolidColorBrush)color.Foreground!.GetBrush(null)).Color;

    private static TextEditor[] LiveEditors(UiShellHandle shell) => shell.Window.GetVisualDescendants().OfType<DocumentEditorView>()
        .Where(view => view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, shell.ViewModel.SelectedDocument))
        .Select(UiTestHost.FindRequiredDescendant<TextEditor>).ToArray();

    private static async Task<EditorAppearanceWindow> OpenAsync(UiShellHandle shell)
    {
        shell.Window.FindControl<MenuItem>("EditorAppearanceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<EditorAppearanceWindow>().Any(w => w.IsVisible));
        return Assert.Single(shell.Window.OwnedWindows.OfType<EditorAppearanceWindow>());
    }

    private static async Task ClickAsync(Window window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyEnabled && button.Bounds is { Width: > 0, Height: > 0 });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
