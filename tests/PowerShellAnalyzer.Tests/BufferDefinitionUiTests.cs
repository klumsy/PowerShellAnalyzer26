using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;

namespace PowerShellAnalyzer.Tests;

public sealed class BufferDefinitionUiTests
{
    [AvaloniaTheory]
    [InlineData("keyboard")]
    [InlineData("context")]
    [InlineData("search")]
    public async Task UnsavedBufferJumpsToDeclarationAndBackWithoutRunning(string route)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        Assert.Null(document.SourcePath);
        const string name = "Get-DraftReading";
        var declaration = route == "context" ? "filter" : "function";
        var source = $"#region @1 Define sample\r\n{declaration} {name} {{\r\n    throw 'Editor lookup must not run this body'\r\n}}\r\n#endregion\r\n\r\n#region @2 Read sample\r\n{name} | Out-Null\r\n#endregion\r\n";
        document.Text = source;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        var call = source.LastIndexOf(name, StringComparison.Ordinal) + 3;
        var target = source.IndexOf(name, StringComparison.Ordinal);
        var folds = Assert.Single(editor.TextArea.LeftMargins.OfType<FoldingMargin>()).FoldingManager;
        await UiTestHost.WaitForAsync(() => folds.AllFoldings.Any(fold => fold.StartOffset == 0));
        var declarationRegion = folds.AllFoldings.First(fold => fold.StartOffset == 0);
        declarationRegion.IsFolded = true;
        editor.CaretOffset = route == "context" ? 0 : call;
        if (route == "context")
        {
            var view = editor.TextArea.TextView;
            view.EnsureVisualLines();
            var position = view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(call)), VisualYPosition.TextMiddle);
            Click(shell.Window, view.TranslatePoint(position - view.ScrollOffset + new Vector(2, 0), shell.Window)!.Value, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Go to Definition") && item.Bounds.Width > 0));
            var action = Assert.Single(view.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Go to Definition"));
            var popup = TopLevel.GetTopLevel(action)!;
            Click(popup, action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value, MouseButton.Left);
        }
        else if (route == "search")
        {
            var search = shell.Window.FindControl<MenuItem>("WorkbenchSearchMenu")!;
            Click(shell.Window, search.TranslatePoint(new Point(search.Bounds.Width / 2, search.Bounds.Height / 2), shell.Window)!.Value,
                MouseButton.Left);
            var action = Assert.Single(search.Items.OfType<MenuItem>(), item => Equals(item.Header, "Go to Definition"));
            await UiTestHost.WaitForAsync(() => search.IsSubMenuOpen && action.Bounds.Width > 0 && TopLevel.GetTopLevel(action) is not null);
            var popup = TopLevel.GetTopLevel(action)!;
            Click(popup, action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value, MouseButton.Left);
        }
        else
        {
            Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        }

        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.CaretOffset == target);
        Assert.False(declarationRegion.IsFolded);
        Assert.Same(document, Assert.Single(owner.Documents));
        Assert.True(document.IsDirty);
        Assert.Equal(source, editor.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        if (route != "search")
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
                route == "context" ? "editor-filter-definition.png" : "editor-buffer-definition.png", shell.ContentRoot)));
        }

        Press(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.CaretOffset == call);
        Press(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.CaretOffset == target);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
        {
            shell.Window.KeyPress(key, modifiers, physical, null);
            shell.Window.KeyRelease(key, modifiers, physical, null);
        }
    }

    private static void Click(TopLevel topLevel, Point point, MouseButton button)
    {
        topLevel.MouseMove(point);
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
    }
}
