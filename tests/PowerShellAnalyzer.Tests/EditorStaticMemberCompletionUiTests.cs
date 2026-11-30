using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorStaticMemberCompletionUiTests
{
    [AvaloniaFact]
    public async Task ClosingTypeBracketOpensNativeStaticMembersAndTabPreservesThePipeline()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1000;
        window.Height = 700;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string head = "[datetime]";
        const string suffix = " | Get-Member # keep";
        var native = await runspace.Session.CompleteAsync(head + suffix, head.Length, TestContext.Current.CancellationToken);
        Assert.All(native, row =>
        {
            Assert.Equal(head.Length, row.ReplacementIndex);
            Assert.Equal(0, row.ReplacementLength);
        });
        var choice = Assert.Single(native, row => row.CompletionText == "::Now");
        Assert.Equal(CompletionKind.Property, choice.Kind);

        editor.Text = head[..^1] + suffix;
        editor.CaretOffset = head.Length - 1;
        Assert.True(view.FocusEditor());
        window.KeyTextInput("]");
        Assert.Equal(head + suffix, editor.Text);
        Assert.Equal(head.Length, editor.CaretOffset);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(native.Select(row => row.CompletionText), view.VisibleCompletionItems);
        Select(window, native, choice);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-static-member-completion.png", shell.ContentRoot)));
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);

        Assert.Equal(head + choice.CompletionText + suffix, editor.Text);
        Assert.Equal(head.Length + choice.CompletionText.Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task TypingTheExplicitMemberOperatorReplacesTheBracketSuggestions()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string head = "[datetime]::";
        var native = await runspace.Session.CompleteAsync(head, head.Length, TestContext.Current.CancellationToken);
        var choice = Assert.Single(native, row => row.CompletionText == "Now");

        foreach (var waitForBracketPopup in new[] { true, false })
        {
            editor.Text = "[datetime";
            editor.CaretOffset = editor.Text.Length;
            Assert.True(view.FocusEditor());
            window.KeyTextInput("]");
            if (waitForBracketPopup)
            {
                await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("::Now"));
            }
            window.KeyTextInput(":");
            window.KeyTextInput(":");
            await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Now"));
            Assert.Equal(native.Select(row => row.CompletionText), view.VisibleCompletionItems);
            Select(window, native, choice);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(head + choice.CompletionText, editor.Text);
            Assert.Equal(editor.Text.Length, editor.CaretOffset);
            Assert.False(view.IsCompletionWindowOpen);
        }
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ClosingBracketDoesNotOpenAListAtAnOccupiedReceiverOrAnIndex()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        foreach (var (before, after) in new[] { ("[datetime", "::Now"), ("$values[1", ""), ("[int[", "]") })
        {
            editor.Text = before + after;
            editor.CaretOffset = before.Length;
            Assert.True(view.FocusEditor());
            window.KeyTextInput("]");
            await Task.Delay(250, TestContext.Current.CancellationToken);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.Equal(before + "]" + after, editor.Text);
            Assert.Equal(before.Length + 1, editor.CaretOffset);
        }
    }

    private static void Select(Window window, IReadOnlyList<CompletionItem> native, CompletionItem choice)
    {
        for (var index = 0; native[index] != choice; index++)
        {
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
    }
}
