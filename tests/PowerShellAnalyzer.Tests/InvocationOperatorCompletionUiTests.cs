using System.Management.Automation.Language;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class InvocationOperatorCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData("& ", "'", "' -Verbose | Out-String # keep", "Survey report.ps1")]
    [InlineData(". ", "\"", "\" -Verbose # keep", "Survey $data.ps1")]
    [InlineData("1 | & ", "'", "", "Survey owner's notes.ps1")]
    public async Task TypingAnOpeningQuoteOffersNativePathsInEditorAndCommandBar(
        string prefix, string quote, string suffix, string wanted)
    {
        var fixture = Directory.CreateTempSubdirectory("psa-quoted-invocation-");
        try
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(fixture.FullName, wanted), "throw 'The completion target must not run'",
                cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(fixture.FullName, "Weather check.ps1"), "", cancellationToken);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var capture = prefix == ". ";
            shell.Window.Width = capture ? 960 : shell.Window.MinWidth;
            shell.Window.Height = capture ? 640 : shell.Window.MinHeight;
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            var directory = fixture.FullName.Replace("'", "''", StringComparison.Ordinal);
            var events = await runspace.Session.ExecuteAsync(new ExecutionRequest($"Set-Location -LiteralPath '{directory}'"),
                cancellationToken);
            await foreach (var item in events.ReadAllAsync(cancellationToken))
            {
                Assert.IsNotType<ErrorReceivedEvent>(item);
            }

            var draft = prefix + quote + suffix;
            var caret = prefix.Length + 1;
            var native = await runspace.Session.CompleteAsync(draft, caret, cancellationToken);
            Assert.All(native, item => Assert.Equal((prefix.Length, suffix.Length == 0 ? 1 : 2),
                (item.ReplacementIndex, item.ReplacementLength)));
            var itemIndex = native.ToList().FindIndex(item => item.ListItemText == wanted);
            Assert.True(itemIndex >= 0);
            var selected = native[itemIndex];
            Assert.Equal(CompletionKind.ProviderItem, selected.Kind);
            Assert.StartsWith(quote, selected.CompletionText);
            Assert.EndsWith(quote, selected.CompletionText);
            var remainder = suffix.Length == 0 ? "" : suffix[1..];
            var result = prefix + selected.CompletionText + remainder;
            var expectedCaret = (prefix + selected.CompletionText).Length;
            var parsed = Parser.ParseInput(result, out _, out var errors);
            Assert.Empty(errors);
            var target = Assert.IsType<CommandAst>(parsed.Find(node => node is CommandAst
                { InvocationOperator: TokenKind.Ampersand or TokenKind.Dot }, searchNestedScriptBlocks: true));
            var path = Assert.IsType<StringConstantExpressionAst>(target.CommandElements[0]);
            Assert.Equal(wanted, Path.GetFileName(path.Value));

            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
            editor.Text = prefix + suffix;
            editor.CaretOffset = prefix.Length;
            Assert.True(view.FocusEditor());
            shell.Window.KeyTextInput(quote);
            Assert.Equal(draft, editor.Text);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal(native.Select(item => item.CompletionText), view.VisibleCompletionItems);
            if (capture)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
                    "editor-quoted-script-path-960.png", shell.ContentRoot)));
            }
            AcceptTab(shell, itemIndex);
            Assert.Equal(result, editor.Text);
            Assert.Equal(expectedCaret, editor.CaretOffset);
            Assert.False(view.IsCompletionWindowOpen);

            var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            Assert.True(command.Focus());
            command.Text = prefix + suffix;
            command.CaretIndex = prefix.Length;
            shell.Window.KeyTextInput(quote);
            Assert.Equal(draft, command.Text);
            await UiTestHost.WaitForAsync(() => popup.IsOpen && native.SequenceEqual(runspace.CommandSuggestions.Select(row => row.Item)));
            AcceptTab(shell, itemIndex);
            Assert.Equal(result, command.Text);
            Assert.Equal(expectedCaret, command.CaretIndex);
            Assert.False(popup.IsOpen);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData("& ")]
    [InlineData(". ")]
    [InlineData("1 | & ")]
    [InlineData("")]
    public async Task TabUsesAnExistingInvocationOperatorButKeepsTheSdkOperatorForABarePath(string prefix)
    {
        var fixture = Directory.CreateTempSubdirectory("psa-invocation-completion-");
        try
        {
            const string fileName = "Sample With Space.ps1";
            var cancellationToken = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(fixture.FullName, fileName), "throw 'Completion must not run this script'",
                cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(fixture.FullName, "Sample Other.ps1"), "", cancellationToken);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            var escapedDirectory = fixture.FullName.Replace("'", "''", StringComparison.Ordinal);
            var events = await runspace.Session.ExecuteAsync(new ExecutionRequest($"Set-Location -LiteralPath '{escapedDirectory}'"),
                cancellationToken);
            await foreach (var item in events.ReadAllAsync(cancellationToken))
            {
                Assert.IsNotType<ErrorReceivedEvent>(item);
            }

            const string token = "./Sam";
            const string suffix = " -Verbose | Out-String # keep";
            var draft = prefix + token + suffix;
            var caret = prefix.Length + "./Sa".Length;
            var sdk = await runspace.Session.CompleteAsync(draft, caret, cancellationToken);
            Assert.Equal(2, sdk.Count);
            var candidate = Assert.Single(sdk, item => item.ListItemText == fileName);
            Assert.Equal(CompletionKind.ProviderItem, candidate.Kind);
            Assert.StartsWith("& ", candidate.CompletionText);
            Assert.Equal(prefix.Length, candidate.ReplacementIndex);
            Assert.Equal(token.Length, candidate.ReplacementLength);
            var insertion = prefix.Length == 0 ? candidate.CompletionText : candidate.CompletionText[2..];
            var expected = prefix + insertion + suffix;
            var expectedCaret = (prefix + insertion).Length;
            var row = sdk.ToList().IndexOf(candidate);

            var document = Assert.Single(shell.ViewModel.Documents);
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
            document.Text = draft;
            document.CaretOffset = caret;
            Assert.True(view.FocusEditor());
            RequestCompletion(shell);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            if (prefix == "& ")
            {
                document.Text = ". " + token + suffix;
                Assert.False(view.IsCompletionWindowOpen);
                document.Text = draft;
                document.CaretOffset = caret;
                RequestCompletion(shell);
                await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            }
            Assert.Equal(sdk.Select(item => item.CompletionText), view.VisibleCompletionItems);
            AcceptTab(shell, row);
            Assert.Equal(expected, document.Text);
            Assert.Equal(expectedCaret, document.CaretOffset);
            Assert.Equal(expectedCaret, editor.CaretOffset);
            Assert.False(view.IsCompletionWindowOpen);
            if (prefix == "& ")
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-invocation-completion.png", shell.ContentRoot)));
            }

            var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            Assert.True(command.Focus());
            command.Text = draft;
            command.CaretIndex = caret;
            RequestCompletion(shell);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            if (prefix == "& ")
            {
                command.Text = ". " + token + suffix;
                command.CaretIndex = caret;
                Assert.Null(shell.ViewModel.ApplySelectedCommandSuggestion(caret));
                command.Text = draft;
                command.CaretIndex = caret;
                RequestCompletion(shell);
                await UiTestHost.WaitForAsync(() => popup.IsOpen);
            }
            Assert.Equal(sdk, runspace.CommandSuggestions.Select(item => item.Item));
            AcceptTab(shell, row);
            Assert.Equal(expected, command.Text);
            Assert.Equal(expectedCaret, command.CaretIndex);
            Assert.False(popup.IsOpen);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void RequestCompletion(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

    private static void AcceptTab(UiShellHandle shell, int row)
    {
        for (var index = 0; index < row; index++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    }
}
