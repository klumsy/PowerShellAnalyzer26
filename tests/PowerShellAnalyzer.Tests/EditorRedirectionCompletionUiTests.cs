using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorRedirectionCompletionUiTests
{
    [AvaloniaFact]
    public async Task SlashOpensNativeRedirectionPathsAndTabPreservesThePipeline()
    {
        using var fixture = new RedirectionFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await fixture.SetRunspaceLocationAsync(shell);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var token = TestContext.Current.CancellationToken;

        var window = shell.Window;
        window.Width = 1000;
        window.Height = 700;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string head = "Get-Date 2>> ";
        const string path = "./logs/";
        const string suffix = " | Out-Null # keep";
        var caret = head.Length + path.Length;
        var native = await runspace.Session.CompleteAsync(head + path + suffix, caret, token);
        Assert.Equal(2, native.Count);
        Assert.All(native, row =>
        {
            Assert.Equal(CompletionKind.ProviderItem, row.Kind);
            Assert.Equal(head.Length, row.ReplacementIndex);
            Assert.Equal(path.Length, row.ReplacementLength);
        });
        var choice = Assert.Single(native, row => row.ListItemText == RedirectionFixture.FileName);
        Assert.StartsWith("'", choice.CompletionText);

        SetDraft(editor, view, head + path[..^1], suffix);
        window.KeyTextInput("/");
        Assert.Equal(head + path + suffix, editor.Text);
        Assert.Equal(caret, editor.CaretOffset);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(native.Select(row => row.CompletionText), view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-redirection-path-completion.png", shell.ContentRoot)));
        SelectAndAccept(shell, native, choice);

        Assert.Equal(head + choice.CompletionText + suffix, editor.Text);
        Assert.Equal(head.Length + choice.CompletionText.Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal("untouched", File.ReadAllText(fixture.TargetPath));
    }

    [AvaloniaTheory]
    [InlineData("Get-Date 2", ">", " | Out-Null # keep")]
    [InlineData("Get-Date >", ">", " | Out-Null # keep")]
    [InlineData("Get-Date *>", " ", " # keep")]
    public async Task EmptyFileRedirectionOpensNativeCandidatesAtTheCaret(string before, string typed, string suffix)
    {
        using var fixture = new RedirectionFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await fixture.SetRunspaceLocationAsync(shell);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var window = shell.Window;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var head = before + typed;
        var native = await runspace.Session.CompleteAsync(head + suffix, head.Length, TestContext.Current.CancellationToken);
        var choice = Assert.Single(native, row => row.ListItemText == RedirectionFixture.RootFile);
        Assert.All(native, row =>
        {
            Assert.Equal(head.Length, row.ReplacementIndex);
            Assert.Equal(0, row.ReplacementLength);
        });

        SetDraft(editor, view, before, suffix);
        window.KeyTextInput(typed);
        Assert.Equal(head + suffix, editor.Text);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(native.Select(row => row.CompletionText), view.VisibleCompletionItems);
        SelectAndAccept(shell, native, choice);

        Assert.Equal(head + choice.CompletionText + suffix, editor.Text);
        Assert.Equal(head.Length + choice.CompletionText.Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task StreamMergesAndOccupiedTargetsDoNotOpenTheRedirectionList()
    {
        using var fixture = new RedirectionFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await fixture.SetRunspaceLocationAsync(shell);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var window = shell.Window;
        SetDraft(editor, view, "Get-Date 2", "");
        window.KeyTextInput(">");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        window.KeyTextInput("&");
        window.KeyTextInput("1");
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal("Get-Date 2>&1", editor.Text);
        Assert.False(view.IsCompletionWindowOpen);

        foreach (var (before, typed, after) in new[]
        {
            ("Get-Date 2", ">", "&1 # keep"),
            ("Get-Date 2", ">", "&"),
            ("Get-Date 2", ">", " ./logs/alpha.log # keep"),
            ("Get-Date 2>", " ", "./logs/alpha.log # keep"),
            ("Get-Date 2>> ./logs", "/", "alpha.log # keep"),
            ("'Get-Date 2", ">", "' # keep"),
            ("# Get-Date 2", ">", "")
        })
        {
            SetDraft(editor, view, before, after);
            window.KeyTextInput(typed);
            await Task.Delay(250, TestContext.Current.CancellationToken);
            Assert.Equal(before + typed + after, editor.Text);
            Assert.Equal(before.Length + typed.Length, editor.CaretOffset);
            Assert.False(view.IsCompletionWindowOpen, $"Opened after typing '{typed}' in '{before}|{after}'.");
        }
    }

    [AvaloniaFact]
    public async Task EscapeAndRunspaceSwitchRetireRedirectionCompletion()
    {
        using var fixture = new RedirectionFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await fixture.SetRunspaceLocationAsync(shell);
        var vm = shell.ViewModel;
        var original = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace;
        Assert.NotSame(original, other);
        vm.SelectedRunspace = original;

        var window = shell.Window;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string head = "Get-Date 2>> ";
        const string path = "./logs/";
        const string suffix = " # keep";

        TypeSlash();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await AssertStillDismissedAsync();

        TypeSlash();
        vm.SelectedRunspace = other;
        vm.SelectedRunspace = original;
        await AssertStillDismissedAsync();

        TypeSlash();
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        var candidate = UiTestHost.FindRequiredDescendant<CompletionList>(window).SelectedItem;
        Assert.NotNull(candidate);
        var span = new AnchorSegment(editor.Document, head.Length, path.Length);
        vm.SelectedRunspace = other;
        vm.SelectedRunspace = original;
        Assert.False(view.IsCompletionWindowOpen);
        candidate.Complete(editor.TextArea, span, EventArgs.Empty);
        Assert.Equal(head + path + suffix, editor.Text);
        Assert.Equal(head.Length + path.Length, editor.CaretOffset);

        void TypeSlash()
        {
            SetDraft(editor, view, head + path[..^1], suffix);
            window.KeyTextInput("/");
        }

        async Task AssertStillDismissedAsync()
        {
            await Task.Delay(250, TestContext.Current.CancellationToken);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.Equal(head + path + suffix, editor.Text);
        }
    }

    private static void SetDraft(TextEditor editor, DocumentEditorView view, string before, string after)
    {
        editor.Text = before + after;
        editor.CaretOffset = before.Length;
        Assert.True(view.FocusEditor());
    }

    private static void SelectAndAccept(UiShellHandle shell, IReadOnlyList<CompletionItem> native, CompletionItem choice)
    {
        for (var i = 0; i < native.Count && native[i] != choice; i++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }

        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    }

    private sealed class RedirectionFixture : IDisposable
    {
        public const string FileName = "two words.log";
        public const string RootFile = "root.log";
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-redirection-completion-");

        public RedirectionFixture()
        {
            var logs = _root.CreateSubdirectory("logs");
            TargetPath = Path.Combine(logs.FullName, FileName);
            File.WriteAllText(TargetPath, "untouched");
            File.WriteAllText(Path.Combine(logs.FullName, "alpha.log"), "");
            File.WriteAllText(Path.Combine(_root.FullName, RootFile), "");
        }

        public string TargetPath { get; }
        public async Task SetRunspaceLocationAsync(UiShellHandle shell)
        {
            var escapedPath = _root.FullName.Replace("'", "''", StringComparison.Ordinal);
            var token = TestContext.Current.CancellationToken;
            var events = await shell.ViewModel.SelectedRunspace!.Session.ExecuteAsync(
                new ExecutionRequest($"Set-Location -LiteralPath '{escapedPath}' -ErrorAction Stop"), token);
            await foreach (var entry in events.ReadAllAsync(token))
            {
                Assert.IsNotType<ErrorReceivedEvent>(entry);
            }
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
