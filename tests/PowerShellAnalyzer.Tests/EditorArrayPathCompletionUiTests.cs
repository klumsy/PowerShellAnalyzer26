using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorArrayPathCompletionUiTests
{
    [AvaloniaFact]
    public async Task SlashOpensNativePathsInTheSecondItemAndTabPreservesTheRestOfTheArray()
    {
        var fixture = Directory.CreateTempSubdirectory("psa-array-path-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var readings = fixture.CreateSubdirectory("readings");
            const string fileName = "East, pier.txt";
            var file = Path.Combine(readings.FullName, fileName);
            await File.WriteAllTextAsync(file, "untouched", token);
            await File.WriteAllTextAsync(Path.Combine(readings.FullName, "West pier.txt"), "", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            var root = fixture.FullName.Replace("'", "''", StringComparison.Ordinal);
            var locationEvents = await runspace.Session.ExecuteAsync(
                new ExecutionRequest($"Set-Location -LiteralPath '{root}' -ErrorAction Stop"), token);
            await foreach (var item in locationEvents.ReadAllAsync(token))
            {
                Assert.IsNotType<ErrorReceivedEvent>(item);
            }

            var window = shell.Window;
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
            const string head = "Get-Item -LiteralPath ./first.txt, ";
            const string path = "./readings/";
            const string suffix = ", ./last.txt | Out-Null # keep";
            var caret = head.Length + path.Length;
            var native = await runspace.Session.CompleteAsync(head + path + suffix, caret, token);
            Assert.Equal(2, native.Count);
            Assert.All(native, row =>
            {
                Assert.Equal(CompletionKind.ProviderItem, row.Kind);
                Assert.Equal(head.Length, row.ReplacementIndex);
                Assert.Equal(path.Length, row.ReplacementLength);
            });
            var choice = Assert.Single(native, row => row.ListItemText == fileName);

            editor.Text = head + path[..^1] + suffix;
            editor.CaretOffset = caret - 1;
            Assert.True(view.FocusEditor());
            window.KeyTextInput("/");
            Assert.Equal(head + path + suffix, editor.Text);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal(native.Select(row => row.CompletionText), view.VisibleCompletionItems);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-array-path-completion.png", shell.ContentRoot)));
            for (var index = 0; index < native.Count && native[index] != choice; index++)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            }
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);

            Assert.Equal(head + choice.CompletionText + suffix, editor.Text);
            Assert.Equal(head.Length + choice.CompletionText.Length, editor.CaretOffset);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
            Assert.Equal("untouched", await File.ReadAllTextAsync(file, token));
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SlashInsideAQuotedArrayExpressionItemOpensSdkPathsAndTabReplacesTheWholeLiteral()
    {
        var fixture = Directory.CreateTempSubdirectory("psa-quoted-array-path-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var readings = fixture.CreateSubdirectory("East, pier");
            const string fileName = "West pier.txt";
            var file = Path.Combine(readings.FullName, fileName);
            await File.WriteAllTextAsync(file, "untouched", token);
            await File.WriteAllTextAsync(Path.Combine(readings.FullName, "alpha.txt"), "", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: fixture.FullName);
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            var root = fixture.FullName.Replace("'", "''", StringComparison.Ordinal);
            var locationEvents = await runspace.Session.ExecuteAsync(
                new ExecutionRequest($"Set-Location -LiteralPath '{root}' -ErrorAction Stop"), token);
            await foreach (var item in locationEvents.ReadAllAsync(token))
            {
                Assert.IsNotType<ErrorReceivedEvent>(item);
            }

            var window = shell.Window;
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
            const string head = "Get-Item -LiteralPath @('./first', ";
            const string path = "'./East, pier/";
            const string closingQuote = "'";
            const string suffix = ", './last') | Out-Null # keep";
            var caret = head.Length + path.Length;
            var native = await runspace.Session.CompleteAsync(head + path + closingQuote + suffix, caret, token);
            Assert.Equal(2, native.Count);
            Assert.All(native, row =>
            {
                Assert.Equal(CompletionKind.ProviderItem, row.Kind);
                Assert.Equal(head.Length, row.ReplacementIndex);
                Assert.Equal(path.Length + closingQuote.Length, row.ReplacementLength);
            });
            var choice = Assert.Single(native, row => row.ListItemText == fileName);

            editor.Text = head + path[..^1] + closingQuote + suffix;
            editor.CaretOffset = caret - 1;
            Assert.True(view.FocusEditor());
            window.KeyPress(Key.Oem2, RawInputModifiers.None, PhysicalKey.Slash, "/");
            window.KeyTextInput("/");
            window.KeyRelease(Key.Oem2, RawInputModifiers.None, PhysicalKey.Slash, "/");
            Assert.Equal(head + path + closingQuote + suffix, editor.Text);
            Assert.Equal(caret, editor.CaretOffset);

            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal(native.Select(row => row.CompletionText), view.VisibleCompletionItems);
            for (var index = 0; index < native.Count && native[index] != choice; index++)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            }
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);

            Assert.Equal(head + choice.CompletionText + suffix, editor.Text);
            Assert.Equal(head.Length + choice.CompletionText.Length, editor.CaretOffset);
            Assert.Equal(suffix, editor.Text[editor.CaretOffset..]);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
            Assert.Equal("untouched", await File.ReadAllTextAsync(file, token));
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }
}
