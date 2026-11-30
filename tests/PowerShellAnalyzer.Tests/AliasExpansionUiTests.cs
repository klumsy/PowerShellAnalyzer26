using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class AliasExpansionUiTests
{
    private const string Alias = "psa-edit";
    private const string NotExpanded = "Alias not expanded. Use a bare command in the selected idle runspace.";

    [AvaloniaFact]
    public async Task ExplicitExpansionPreservesTheDraftAndIsOneUndoStep()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        const string prefix = "# Keep this\r\nWrite-Output 1; ";
        const string suffix = " -InputObject 'kept' # Keep this too\r\n";
        var document = shell.ViewModel.SelectedDocument!;
        var editor = SetDraft(shell, prefix + "psa-edi", suffix);

        shell.Window.KeyTextInput("t");
        shell.Window.KeyTextInput(" ");
        const string edited = prefix + "psa-edit " + suffix;
        // Let asynchronous editor work settle; typing does not rewrite the alias.
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal(edited, document.Text);
        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        editor.CaretOffset = prefix.Length + 3;

        ExpandWithKeyboard(shell);
        const string expanded = prefix + "Write-Output " + suffix;
        await UiTestHost.WaitForAsync(() => document.Text == expanded);
        Assert.Equal(prefix.Length + "Write-Output".Length, editor.CaretOffset);
        Assert.Equal(0, editor.SelectionLength);
        Assert.False(GetEditorView(shell).IsCompletionWindowOpen);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-alias-expansion.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
        Assert.Equal(edited, document.Text);
        shell.Window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.Y, null);
        Assert.Equal(expanded, document.Text);

        editor = SetDraft(shell, Alias, "");
        shell.Window.KeyTextInput(";");
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal(Alias + ";", document.Text);
        Assert.Equal(Alias.Length + 1, editor.CaretOffset);
    }

    [AvaloniaFact]
    public async Task MenuAndShortcutUseLiveAliasesFromOnlyTheSelectedRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = shell.ViewModel.SelectedDocument!;
        var first = shell.ViewModel.SelectedRunspace!;
        await RunSetupAsync(shell, "Set-Alias psa-edit Get-Item");
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = shell.ViewModel.SelectedRunspace!;
        Assert.NotSame(first, second);

        await AssertNotExpandedAsync(shell, Alias, "");
        await RunSetupAsync(shell, "Set-Alias psa-edit Get-Location");
        SetDraft(shell, "Write-Output 1 | " + Alias, " # end");
        var item = shell.Window.FindControl<MenuItem>("ExpandAliasMenuItem")!;
        var editMenu = Assert.IsType<MenuItem>(item.Parent);
        Click(editMenu);
        await UiTestHost.WaitForAsync(() => editMenu.IsSubMenuOpen && item.Bounds.Height > 0);
        Click(item);
        await UiTestHost.WaitForAsync(() => document.Text == "Write-Output 1 | Get-Location # end");

        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        SetDraft(shell, Alias, " 'argument'");
        ExpandWithKeyboard(shell);
        await UiTestHost.WaitForAsync(() => document.Text == "Write-Output 'argument'");

        shell.ViewModel.SelectedRunspace = first;
        SetDraft(shell, Alias, " 'argument'");
        ExpandWithKeyboard(shell);
        await UiTestHost.WaitForAsync(() => document.Text == "Get-Item 'argument'");

        void Click(Control control)
        {
            var root = TopLevel.GetTopLevel(control)!;
            var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            var point = control.TranslatePoint(center, root)!.Value;
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task ShortcutLeavesArgumentsCommentsStringsPathsSelectionsAndCommandBarAlone()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        foreach (var (before, after) in new[]
        {
            ("Write-Output psa-edi", ""),
            ("Write-Output -InputObject psa-edi", " # suffix"),
            ("# psa-edi", "\nWrite-Output 1"),
            ("<#\npsa-edi", "\n#>"),
            ("'psa-edi", "'"),
            ("\"$(psa-edi", ")\""),
            ("@'\npsa-edi", "\n'@"),
            ("./psa-edi", ""),
            ("Directory\\psa-edi", ""),
            ("psa-edi", ".ps1"),
            ("& psa-edi", ""),
            ("function Test-PsaScope { psa-edi", " }")
        })
        {
            SetDraft(shell, before, after);
            shell.Window.KeyTextInput("t");
            await AssertNotExpandedAsync(shell, before + "t", after, resetDraft: false);
        }

        var editor = SetDraft(shell, Alias, "");
        editor.Select(0, Alias.Length);
        ExpandWithKeyboard(shell);
        Assert.Equal(Alias, editor.SelectedText);

        var commandBox = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!
            .FindControl<TextBox>("CommandBox")!;
        Assert.True(commandBox.Focus());
        commandBox.Text = "psa-edi";
        commandBox.CaretIndex = commandBox.Text.Length;
        shell.Window.KeyTextInput("t");
        shell.Window.KeyTextInput(";");
        ExpandWithKeyboard(shell);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal(Alias + ";", commandBox.Text);
        Assert.Equal(Alias, editor.Text);
    }

    [AvaloniaFact]
    public async Task DiscardsLateRepliesEvenWhenTheOriginalEditorStateIsRestored()
    {
        var session = new DelayedAliasSession();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(session));
        var vm = shell.ViewModel;
        var document = vm.SelectedDocument!;
        var runspace = vm.SelectedRunspace!;
        vm.NewDocumentCommand.Execute(null);
        var otherDocument = vm.SelectedDocument!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = vm.SelectedRunspace!;
        vm.SelectedDocument = document;
        vm.SelectedRunspace = runspace;
        var editor = SetDraft(shell, Alias, "");

        foreach (var invalidate in new Action[]
        {
            () => { vm.SelectedRunspace = otherRunspace; vm.SelectedRunspace = runspace; },
            () => { vm.SelectedDocument = otherDocument; vm.SelectedDocument = document; GetEditorView(shell).FocusEditor(); },
            () => { editor.CaretOffset--; editor.CaretOffset++; },
            () => { runspace.IsBusy = true; runspace.IsBusy = false; },
            () =>
            {
                shell.Window.KeyTextInput("x");
                shell.Window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            }
        })
        {
            editor = SetDraft(shell, Alias, "");
            ExpandWithKeyboard(shell);
            var pending = Assert.IsType<AliasRequest>(session.Pending);
            Assert.False(pending.CancellationToken.IsCancellationRequested);

            invalidate();
            Assert.True(pending.CancellationToken.IsCancellationRequested);
            pending.Reply.SetResult(new AliasExpansion(0, Alias.Length, "Write-Output"));
            session.Pending = null;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(Alias, document.Text);
        }

        SetDraft(shell, Alias, "");
        ExpandWithKeyboard(shell);
        Assert.IsType<AliasRequest>(session.Pending).Reply.SetResult(new AliasExpansion(0, Alias.Length, "Write-Output"));
        await UiTestHost.WaitForAsync(() => document.Text == "Write-Output");
    }

    private static DocumentEditorView GetEditorView(UiShellHandle shell) =>
        UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);

    private static TextEditor SetDraft(UiShellHandle shell, string before, string after)
    {
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = before + after;
        var editorView = GetEditorView(shell);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        Assert.True(editorView.FocusEditor());
        editor.CaretOffset = before.Length;
        editor.TextArea.ClearSelection();
        return editor;
    }

    private static void ExpandWithKeyboard(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.L, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.L, null);

    private static async Task AssertNotExpandedAsync(UiShellHandle shell, string before, string after, bool resetDraft = true)
    {
        if (resetDraft)
        {
            SetDraft(shell, before, after);
        }

        shell.ViewModel.StatusText = "Ready";
        ExpandWithKeyboard(shell);
        await UiTestHost.WaitForAsync(() => shell.ViewModel.StatusText == NotExpanded);
        Assert.Equal(before + after, shell.ViewModel.SelectedDocument!.Text);
        Assert.Equal(before.Length, shell.ViewModel.SelectedDocument.CaretOffset);
    }

    private static async Task RunSetupAsync(UiShellHandle shell, string script)
    {
        var runspace = shell.ViewModel.SelectedRunspace!;
        runspace.CommandText = script;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal("Completed with 0 outputs and 0 errors.", runspace.StatusText);
    }

    private sealed record AliasRequest(CancellationToken CancellationToken)
    {
        // A deliberately noncooperative lookup: cancellation does not complete this task.
        public TaskCompletionSource<AliasExpansion?> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class DelayedAliasSession : IPowerShellSession, IPowerShellSessionManager
    {
        public AliasRequest? Pending { get; set; }
        public string Name => "delayed-aliases";

        public Task<AliasExpansion?> GetAliasExpansionAsync(string scriptText, int caretOffset, CancellationToken cancellationToken) =>
            (Pending = new AliasRequest(cancellationToken)).Reply.Task;

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken) => Task.FromResult<IPowerShellSession>(this);
        public IReadOnlyList<BreakpointInfo> GetBreakpointSnapshot() => [];
        public Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]);
        public Task<IReadOnlyList<CompletionItem>> CompleteAsync(string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        public Task<string> GetPromptTextAsync(CancellationToken cancellationToken) => Task.FromResult("PS> ");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<ChannelReader<SessionEvent>> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompletionItem>> CompletePausedDebuggerAsync(DebugStopInfo stop, string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<HelpContent> GetHelpAsync(string commandName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProviderEntry>> GetChildrenAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BreakpointInfo?> ToggleLineBreakpointAsync(string sourcePath, int line, int column, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BreakpointInfo> AddLineBreakpointAsync(string sourcePath, int line, CancellationToken cancellationToken,
            bool deferBinding) =>
            throw new NotSupportedException();
        public Task<bool> SetBreakpointEnabledAsync(int breakpointId, bool enabled, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> SetLineBreakpointConditionAsync(int breakpointId, string? condition, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RemoveBreakpointAsync(int breakpointId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ResumeDebuggerAsync(DebugResumeActionKind action, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteDebuggerCommandAsync(string commandText, int frameIndex, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<DebuggerWatchResult> EvaluatePausedWatchAsync(string expression, int frameIndex, DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteWatchExpressionAsync(string expression, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop, int debuggerFrame,
            CancellationToken cancellationToken, bool evaluateDeferred) => throw new NotSupportedException();
        public Task SetInspectablePropertyAsync(object target, string propertyName, object? value, CancellationToken cancellationToken,
            DebugStopInfo? debuggerStop, int debuggerFrame) => throw new NotSupportedException();
    }
}
