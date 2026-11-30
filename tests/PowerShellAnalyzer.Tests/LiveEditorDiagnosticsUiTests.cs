using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class LiveEditorDiagnosticsUiTests
{
    [AvaloniaFact]
    public async Task AutoParseShowsSameLineIssuesAndNavigatesByColumnInBothDirections()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Find<TextEditor>(shell, "Editor");
        var issueList = Find<ListBox>(shell, "ParseIssueList");
        var next = Find<Button>(shell, "NextParseIssueButton");
        var previous = Find<Button>(shell, "PreviousParseIssueButton");
        var issueContext = Find<TextBlock>(shell, "ActiveParseIssueText");

        editor.Text = """
            # Editor diagnostics update as you type.
            $name = 'PowerShell'
            Write-Output @; Write-Output @
            Write-Output $name
            """;
        Assert.False(document.HasParseIssues);
        await UiTestHost.WaitForAsync(() => document.ParseIssues.Count == 2);
        Assert.Equal("2 parse issues", Find<TextBlock>(shell, "ParseStatusText").Text);
        Assert.Equal(0, editor.CaretOffset);

        Click(next);
        AssertIssue(0, 14);
        Click(next);
        AssertIssue(1, 30);
        Click(next);
        AssertIssue(0, 14);
        Click(previous);
        AssertIssue(1, 30);
        Click(previous);
        AssertIssue(0, 14);

        issueList.SelectedIndex = 1;
        AssertIssue(1, 30);
        var screenshot = await UiTestHost.CaptureAsync(shell.Window, "live-editor-diagnostics.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshot));

        editor.Text = "Write-Output 'fixed'";
        Assert.Empty(document.ParseIssues);
        Assert.Null(document.ActiveParseIssue);
        await UiTestHost.WaitForAsync(() => document.ParseSummary == "Parse succeeded.");
        Assert.False(issueList.IsEffectivelyVisible);

        void AssertIssue(int index, int column)
        {
            Assert.Equal((3, column), (document.CaretLine, document.CaretColumn));
            Assert.Same(document.ParseIssues[index], document.ActiveParseIssue);
            Assert.Contains($"Ln 3, Col {column}:", issueContext.Text);
            Assert.Equal(index, issueList.SelectedIndex);
        }
    }

    [AvaloniaFact]
    public async Task F8BypassesDebounceAndAnOlderParseCannotReplaceAnEditBackToTheSameText()
    {
        var parser = new ControlledParser();
        await using var shell = await LaunchAsync(parser);
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var editor = Find<TextEditor>(shell, "Editor");
        const string text = "# diagnostic: same\nif ($true) {\n    42\n}";

        editor.Text = text;
        Assert.Equal("Waiting to parse...", document.ParseSummary);
        Assert.False(parser.TryTake(out _));
        PressF8(shell, editor);
        var staleTask = Assert.IsAssignableFrom<Task>(vm.ParseDocumentCommand.ExecutionTask);
        Assert.True(parser.TryTake(out var stale));
        Assert.Equal(text, stale!.Text);
        Assert.Equal("Parsing...", document.ParseSummary);

        editor.Text = "# diagnostic: intermediate";
        editor.Text = text;
        Assert.True(stale.Token.IsCancellationRequested);
        Assert.False(parser.TryTake(out _));

        var latest = await parser.NextAsync();
        Assert.Equal(text, latest.Text);
        var currentFold = new ScriptFold(text.IndexOf('{'), text.Length, ScriptFoldKind.Block, "current fold");
        latest.Complete("New revision", [currentFold]);
        await UiTestHost.WaitForAsync(() => document.HasParseIssues);

        stale.Complete("Old revision");
        await staleTask;
        Assert.Equal("New revision", Assert.Single(document.ParseIssues).Message);
        Assert.Equal(currentFold, Assert.Single(document.Outline!.Folds));
        Assert.False(parser.TryTake(out _));
    }

    [AvaloniaFact]
    public async Task LateParseOnInactiveTabDoesNotReplaceTheActiveEditorOrWorkbenchStatus()
    {
        var parser = new ControlledParser();
        await using var shell = await LaunchAsync(parser);
        var vm = shell.ViewModel;
        var original = Assert.Single(vm.Documents);
        original.Text = "# diagnostic: background";
        var backgroundTask = vm.ParseDocumentCommand.ExecuteAsync(null);
        var background = await parser.NextAsync();

        vm.NewDocumentCommand.Execute(null);
        var active = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        await UiTestHost.WaitForAsync(() => Find<TextEditor>(shell, "Editor").Text == active.Text);
        var activeEditor = Find<TextEditor>(shell, "Editor");
        activeEditor.Text = "# diagnostic: foreground";
        PressF8(shell, activeEditor);
        var foregroundTask = Assert.IsAssignableFrom<Task>(vm.ParseDocumentCommand.ExecutionTask);
        Assert.NotSame(backgroundTask, foregroundTask);
        var foreground = await parser.NextAsync();
        Assert.Equal(active.Text, foreground.Text);
        foreground.Complete();
        await foregroundTask;
        const string runspaceStatus = "Debugger status stays independent.";
        vm.StatusText = runspaceStatus;

        background.Complete("Background issue");
        await backgroundTask;

        Assert.Equal("Background issue", Assert.Single(original.ParseIssues).Message);
        Assert.Empty(active.ParseIssues);
        Assert.Equal("Parse succeeded.", Find<TextBlock>(shell, "ParseStatusText").Text);
        Assert.Equal(runspaceStatus, vm.StatusText);
        Assert.Equal(active.Text, activeEditor.Text);
        Assert.Equal(0, activeEditor.CaretOffset);
    }

    [AvaloniaFact]
    public async Task TurningOffAutoParseCancelsItButF8StillParsesWithoutExecuting()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var editor = Find<TextEditor>(shell, "Editor");
        var toggle = Assert.IsType<MenuItem>(shell.Window.FindControl<MenuItem>("AutoParseMenuItem"));
        var runspace = Assert.Single(vm.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0 &&
            runspace.StatusText.StartsWith("Loaded", StringComparison.Ordinal));
        var status = runspace.StatusText;

        Assert.True(toggle.IsChecked);
        editor.Text = "Write-Output @";
        toggle.SetCurrentValue(MenuItem.IsCheckedProperty, false);
        Assert.False(vm.AutoParse);
        Assert.Equal("Auto Parse off. Press F8 to parse.", document.ParseSummary);
        Assert.Empty(document.ParseIssues);

        editor.Text = "throw 'F8 must not execute this script'";
        PressF8(shell, editor);
        await Assert.IsAssignableFrom<Task>(vm.ParseDocumentCommand.ExecutionTask);
        Assert.Equal("Parse succeeded.", document.ParseSummary);
        Assert.Empty(document.ParseIssues);
        Assert.False(runspace.IsBusy);
        Assert.Equal(status, runspace.StatusText);
    }

    [AvaloniaFact]
    public async Task ClosingATabCancelsItsParseAndRejectsALateReply()
    {
        var parser = new ControlledParser();
        await using var shell = await LaunchAsync(parser);
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        document.LoadPersistedText("# diagnostic: closing");
        var task = vm.ParseDocumentCommand.ExecuteAsync(null);
        var request = await parser.NextAsync();

        await vm.CloseDocumentCommand.ExecuteAsync(document);
        Assert.DoesNotContain(document, vm.Documents);
        Assert.True(request.Token.IsCancellationRequested);
        request.Complete("Closed tab issue");
        await task;
        Assert.Empty(document.ParseIssues);
    }

    private static Task<UiShellHandle> LaunchAsync(ControlledParser parser) =>
        UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IScriptParseService>(parser));

    private static T Find<T>(UiShellHandle shell, string name) where T : Control =>
        UiTestHost.FindRequiredDescendant<T>(shell.Window, name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressF8(UiShellHandle shell, TextEditor editor)
    {
        editor.TextArea.Focus();
        shell.Window.KeyPress(Key.F8, RawInputModifiers.None, PhysicalKey.F8, null);
    }

    private sealed class ControlledParser : IScriptParseService
    {
        private readonly Channel<Request> _requests = Channel.CreateUnbounded<Request>();

        public Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken)
        {
            if (!scriptText.StartsWith("# diagnostic:", StringComparison.Ordinal))
            {
                return Task.FromResult(new ScriptParseResult([], [], false));
            }

            var request = new Request(scriptText, cancellationToken);
            Assert.True(_requests.Writer.TryWrite(request));
            return request.Result;
        }

        public bool TryTake(out Request? request) => _requests.Reader.TryRead(out request);

        public Task<Request> NextAsync() => _requests.Reader.ReadAsync(TestContext.Current.CancellationToken)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    private sealed record Request(string Text, CancellationToken Token)
    {
        // Deliberately ignore cancellation so tests can deliver a result after the request is invalidated.
        private readonly TaskCompletionSource<ScriptParseResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ScriptParseResult> Result => _result.Task;
        public void Complete(string? message = null, IReadOnlyList<ScriptFold>? folds = null) =>
            _result.SetResult(new ScriptParseResult(message is null ? [] : [new ParseIssue(message, 1, 1, "#", 0, 1)],
                folds ?? [], false));
    }
}
