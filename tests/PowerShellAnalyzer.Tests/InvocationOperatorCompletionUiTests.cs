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
