using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class LiteralArgumentHintsUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TabAcceptsOneQuotedLiteralWithoutExecutingTheCommand(bool inEditor)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1260;
        window.Height = 830;
        var runspace = owner.SelectedRunspace!;
        if (inEditor)
        {
            var document = owner.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var prefix = "#region @1 Route briefing\n" + LiteralArgumentHintsTests.Declaration + "\nGet-PsaRelayHint -Site ";
            const string suffix = " -Verbose # preserve this\n#endregion";
            document.Text = prefix + "\"PriTypo\"" + suffix;
            document.CaretOffset = prefix.Length + 4;
            Assert.True(editor.FocusEditor());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains("\"Price `$tier\""));
            var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
            Assert.Contains("Suggested value of -Station", details.FindControl<TextBlock>("CandidateDetails")!.Text);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "literal-argument-hints.png", shell.ContentRoot)));
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => document.Text == prefix + "\"Price `$tier\"" + suffix);
        }
        else
        {
            var token = TestContext.Current.CancellationToken;
            var stream = await runspace.Session.ExecuteAsync(new ExecutionRequest(LiteralArgumentHintsTests.Declaration), token);
            await foreach (var entry in stream.ReadAllAsync(token)) Assert.IsNotType<ErrorReceivedEvent>(entry);
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            const string prefix = "Get-PsaRelayHint -Site ";
            const string suffix = " -ErrorAction Stop # leave this exactly";
            command.Text = prefix + "Fi" + suffix;
            command.CaretIndex = prefix.Length + 2;
            Assert.True(command.Focus());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            var item = Assert.Single(runspace.CommandSuggestions).Item;
            Assert.Equal("Fisher's Point", item.CompletionText);
            Assert.Equal("'Fisher''s Point'", item.VerifiedParameterValueInsertion);
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'Fisher''s Point'" + suffix);
        }
        Assert.DoesNotContain(runspace.TranscriptBlocks, entry => entry.HasCommandText);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
