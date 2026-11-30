using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorLoopLabelCompletionTests
{
    [Theory]
    [InlineData(":outer while (1) { :inner while (1) { continue ^ } }", "", "outer,inner")]
    [InlineData(":outer while (1) { break ^ }", "", "outer")]
    [InlineData(":outer while (1) { :inner while (1) { break ou^ } }", "ou", "outer")]
    public async Task ExplicitEditorAndReplRetainSdkLabelOrderAndSpan(string marked, string token, string expected)
    {
        await using var session = new PowerShellSession("loop-label-completion");
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        var cancellationToken = TestContext.Current.CancellationToken;
        var sdk = await session.CompleteAsync(text, caret, cancellationToken);

        Assert.Equal(expected.Split(','), sdk.Select(item => item.CompletionText));
        Assert.All(sdk, item =>
        {
            Assert.Equal(CompletionKind.Text, item.Kind);
            Assert.Equal(caret - token.Length, item.ReplacementIndex);
            Assert.Equal(token.Length, item.ReplacementLength);
        });
        Assert.Equal(sdk, await session.CompleteEditorAsync(text, caret, cancellationToken));
    }

    [AvaloniaFact]
    public async Task TypingSpaceAndTabInsertsTheFirstSdkLoopLabelWithoutChangingTheSuffix()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = shell.ViewModel.SelectedDocument!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string prefix = ":outer while (1) {\n    :inner while (1) {\n        continue";
        const string suffix = "\n    }\n} # keep both closing braces";
        document.Text = prefix + suffix;
        document.CaretOffset = prefix.Length;
        Assert.True(view.FocusEditor());

        var sdk = await runspace.Session.CompleteAsync(prefix + " " + suffix, prefix.Length + 1,
            TestContext.Current.CancellationToken);
        Assert.Equal(["outer", "inner"], sdk.Select(item => item.CompletionText));
        Assert.All(sdk, item =>
        {
            Assert.Equal(prefix.Length + 1, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
        });

        shell.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        shell.Window.KeyTextInput(" ");
        shell.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(prefix + " " + suffix, document.Text);
        Assert.Equal(sdk.Select(item => item.CompletionText), view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-loop-label-completion.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        shell.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(prefix + " outer" + suffix, document.Text);
        Assert.Equal((prefix + " outer").Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }
}
