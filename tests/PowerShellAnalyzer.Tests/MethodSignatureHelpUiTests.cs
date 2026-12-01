using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class MethodSignatureHelpUiTests
{
    [AvaloniaFact]
    public async Task EditorOverloadsFollowARealCommaEditAndDoNotEditTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string head = "# Browse overloads without executing the script\n('North relay').Substring(2";
        const string tail = ") | Out-String";
        editor.Text = head + tail;
        editor.CaretOffset = head.Length;
        Assert.True(view.FocusEditor());
        Request(window);

        CommandSignatureCard? Current() => view.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault();
        await UiTestHost.WaitForAsync(() => Active(Current()) == "startIndex");
        var card = Assert.IsType<CommandSignatureCard>(Current());
        var signature = Assert.IsType<CommandSignatureViewModel>(card.DataContext);
        Assert.True(signature.IsDotNetMethod);
        Assert.Equal(".NET method | string", signature.Origin);
        Assert.Equal("1/2", signature.SetCounter);
        Press(window, Key.PageDown, PhysicalKey.PageDown);
        Assert.Equal("2/2", signature.SetCounter);
        Assert.Equal(head.Length, editor.CaretOffset);
        window.KeyTextInput(", ");
        await UiTestHost.WaitForAsync(() => Active(card) == "length");
        Assert.Same(card, Current());
        Assert.Equal(head + ", " + tail, editor.Text);
        Assert.Equal(head.Length + 2, editor.CaretOffset);
        Assert.True(view.IsEditorFocused);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Contains("Argument 2", Assert.IsType<CommandSignatureViewModel>(card.DataContext).ActiveParameterDetails);
        var topLeft = card.TranslatePoint(default, window)!.Value;
        Assert.True(new Rect(window.ClientSize).Contains(new Rect(topLeft, card.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-method-signature-overload-700.png", shell.ContentRoot)));
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => Current() is null);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task CommandBarShowsTheVerifiedMethodAndDismissesItWithoutSubmitting()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        var card = workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!;
        const string first = "[Math]::Max([Math]::Min(1, 2)";
        const string tail = ") | Out-String";
        Assert.True(command.Focus());
        window.KeyTextInput(first + tail);
        command.CaretIndex = first.Length;
        Request(window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && Active(card) == "val1");
        window.KeyTextInput(", ");
        await UiTestHost.WaitForAsync(() => popup.IsOpen && Active(card) == "val2");
        Assert.True(command.IsFocused);
        Assert.Equal(first + ", " + tail, command.Text);
        Assert.Equal(first.Length + 2, command.CaretIndex);
        Assert.False(workspace.FindControl<Popup>("CommandSuggestionPopup")!.IsOpen);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "command-method-signature-overload.png", shell.ContentRoot)));
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(popup.IsOpen);
        Assert.Equal(first + ", " + tail, runspace.CommandText);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static string? Active(CommandSignatureCard? card) =>
        card?.DataContext is CommandSignatureViewModel { IsRefreshing: false } model ? model.ActiveParameterLabel : null;

    private static void Request(Window window) => Press(window, Key.Space, PhysicalKey.Space,
        RawInputModifiers.Control | RawInputModifiers.Shift);

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
