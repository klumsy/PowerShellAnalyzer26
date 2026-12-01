using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class LiveEditorDiagnosticsUiTests
{
    [AvaloniaFact]
    public async Task ParseIssuesKeepEditorHeightUntilTheUserOpensTheirDocumentList()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Documents);
        var editor = Find<TextEditor>(shell, "Editor");
        const string broken = "# Diagnostics layout\nWrite-Output @; Write-Output @";
        editor.Text = "# Diagnostics layout\nWrite-Output 'valid'";
        await UiTestHost.WaitForAsync(() => first.ParseSummary == "Parse succeeded." &&
            window.Bounds.Width == window.MinWidth && window.Bounds.Height == window.MinHeight && editor.Bounds.Height > 0);
        var cleanHeight = editor.Bounds.Height;
        editor.Text = broken;
        await UiTestHost.WaitForAsync(() => first.ParseIssues.Count == 2 &&
            Find<ToggleButton>(shell, "EditorProblemsToggle").Bounds.Height > 0);
        var issues = Find<ListBox>(shell, "ParseIssueList");
        var toggle = Find<ToggleButton>(shell, "EditorProblemsToggle");
        Assert.False(issues.IsEffectivelyVisible);
        Assert.False(toggle.IsChecked);
        Assert.InRange(editor.Bounds.Height, cleanHeight - 2, cleanHeight + 2);

        Click(Find<Button>(shell, "NextParseIssueButton"));
        Assert.Same(first.ParseIssues[0], first.ActiveParseIssue);
        Assert.Equal(first.ParseIssues[0].StartOffset, editor.CaretOffset);
        Assert.False(issues.IsEffectivelyVisible);
        await CaptureAsync("editor-problems-collapsed-700.png");

        ToggleWithSpace(toggle);
        await UiTestHost.WaitForAsync(() => issues is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        Assert.True(first.IsParseIssueListOpen);
        Assert.InRange(editor.Bounds.Height, 60, cleanHeight - 30);
        Assert.Equal(first.ParseIssues[0].StartOffset, editor.CaretOffset);
        await CaptureAsync("editor-problems-expanded-700.png");

        vm.NewDocumentCommand.Execute(null);
        var second = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        Assert.NotSame(first, second);
        second.Text = broken;
        await UiTestHost.WaitForAsync(() => second.ParseIssues.Count == 2 &&
            Find<ToggleButton>(shell, "EditorProblemsToggle").DataContext == second);
        Assert.False(Find<ListBox>(shell, "ParseIssueList").IsEffectivelyVisible);
        Assert.False(second.IsParseIssueListOpen);

        vm.SelectedDocument = first;
        await UiTestHost.WaitForAsync(() => Find<ListBox>(shell, "ParseIssueList") is
            { IsEffectivelyVisible: true, Bounds.Height: > 0 } list && ReferenceEquals(list.DataContext, first));
        ToggleWithSpace(Find<ToggleButton>(shell, "EditorProblemsToggle"));
        await UiTestHost.WaitForAsync(() => !Find<ListBox>(shell, "ParseIssueList").IsEffectivelyVisible);
        Assert.False(first.IsParseIssueListOpen);
        Assert.InRange(Find<TextEditor>(shell, "Editor").Bounds.Height, cleanHeight - 2, cleanHeight + 2);

        void ToggleWithSpace(ToggleButton button)
        {
            Assert.True(button.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        }

        async Task CaptureAsync(string name) =>
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, name, shell.ContentRoot)));
    }

    [AvaloniaTheory]
    [InlineData(700)]
    [InlineData(900)]
    public async Task NextIssueRevealsTheUnderlinedTokenNotJustItsCaret(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = width;
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Find<TextEditor>(shell, "Editor");
        var view = editor.TextArea.TextView;
        editor.Text = "$padding = '" + new string('a', 128) + "'; Write-Output @; Write-Output @\nWrite-Output @";
        Assert.True(editor.TextArea.Focus());
        await UiTestHost.WaitForAsync(() => document.ParseIssues.Count == 3 && view.VisualLinesValid);
        var offscreen = document.ParseIssues[0];
        Assert.True(Position(offscreen.StartOffset).X >= view.Bounds.Width);

        foreach (var issue in document.ParseIssues)
        {
            Click(Find<Button>(shell, "NextParseIssueButton"));
            Assert.Same(issue, document.ActiveParseIssue);
            Assert.Equal(issue.StartOffset, editor.CaretOffset);
            await UiTestHost.WaitForAsync(() => view.VisualLinesValid && new Rect(view.Bounds.Size).Contains(Position(issue.StartOffset)));
            var end = Position(Math.Max(issue.EndOffset, issue.StartOffset + 1));
            Assert.True(end.X <= view.Bounds.Width,
                $"Diagnostic ends at {end.X:F1} in a {view.Bounds.Width:F1}-DIP text viewport (line {issue.Line}, column {issue.Column}).");
            if (ReferenceEquals(issue, offscreen))
            {
                Assert.True(view.HorizontalOffset > 0);
                var start = Position(issue.StartOffset);
                var overGlyph = new Point((start.X + end.X) / 2, start.Y);
                shell.Window.MouseMove(view.TranslatePoint(overGlyph, shell.Window)!.Value);
                await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.Name == "EditorDiagnosticTipText" && text.IsEffectivelyVisible && text.Text == issue.DisplayText));
                Assert.Equal(issue.StartOffset, editor.CaretOffset);
                if (width == 700)
                {
                    Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
                        "editor-diagnostic-token-revealed-700.png", shell.ContentRoot)));
                }
            }
        }

        Point Position(int offset) => view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)),
            VisualYPosition.TextMiddle) - view.ScrollOffset;
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiagnosticHoverTracksTheRenderedSpanRatherThanTheCaret(bool wrap)
    {
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 900;
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Find<TextEditor>(shell, "Editor");
        var view = editor.TextArea.TextView;
        editor.WordWrap = wrap;
        editor.Text = "# A different line from both diagnostics.\n$padding = '" + new string('a', 128) +
            "'; Write-Output @; Write-Output @\n# End";
        await UiTestHost.WaitForAsync(() => document.ParseIssues.Count == 2);
        var first = document.ParseIssues[0];
        var second = document.ParseIssues[1];
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = second.StartOffset;
        if (!wrap)
        {
            var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
            await UiTestHost.WaitForAsync(() => scroller.Extent.Width > scroller.Viewport.Width);
            scroller.Offset = new Vector(scroller.Extent.Width - scroller.Viewport.Width, scroller.Offset.Y);
        }

        await UiTestHost.WaitForAsync(() =>
        {
            view.EnsureVisualLines();
            var line = view.GetVisualLine(first.Line);
            return line is not null && (wrap ? line.TextLines.Count > 1 : view.HorizontalOffset > 0) &&
                new Rect(view.Bounds.Size).Contains(At(first.StartOffset));
        });

        Move(first.StartOffset);
        await UiTestHost.WaitForAsync(() => VisibleTip()?.Text == first.DisplayText);
        Assert.Same(second, document.ActiveParseIssue);
        Assert.Equal(second.StartOffset, editor.CaretOffset);
        Assert.Null(ToolTip.GetTip(editor));
        if (wrap)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-diagnostic-hover-wrapped.png", shell.ContentRoot)));
        }

        Move(first.StartOffset - 2);
        await Task.Delay(TimeSpan.FromMilliseconds(750), token);
        Assert.Null(VisibleTip());
        Assert.False(ToolTip.GetIsOpen(view));
        Assert.Same(second, document.ActiveParseIssue);

        Move(second.StartOffset);
        await UiTestHost.WaitForAsync(() => VisibleTip()?.Text == second.DisplayText);
        editor.Text = "Write-Output 'fixed'";
        Assert.False(ToolTip.GetIsOpen(view));
        Assert.Null(ToolTip.GetTip(view));

        Point At(int offset) => view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)), VisualYPosition.TextMiddle)
            - view.ScrollOffset + new Vector(2, 0);

        void Move(int offset) => window.MouseMove(view.TranslatePoint(At(offset), window)!.Value);

        TextBlock? VisibleTip() => window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
            text.Name == "EditorDiagnosticTipText" && text.IsEffectivelyVisible && text.Bounds.Width > 0);
    }

    [AvaloniaFact]
    public async Task FoldingHidesADiagnosticTipUntilTheActualTextIsVisibleAgain()
    {
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Find<TextEditor>(shell, "Editor");
        var view = editor.TextArea.TextView;
        var margin = Assert.Single(editor.TextArea.LeftMargins.OfType<FoldingMargin>());
        editor.Text = "#region Sample\nWrite-Output @\n#endregion\n# Tail";
        await UiTestHost.WaitForAsync(() => document.HasParseIssues && margin.FoldingManager.AllFoldings.Any());
        var issue = Assert.Single(document.ParseIssues);
        var fold = Assert.Single(margin.FoldingManager.AllFoldings);

        Move(issue.StartOffset);
        await UiTestHost.WaitForAsync(() => ToolTip.GetTip(view) is TextBlock { Name: "EditorDiagnosticTipText" });
        fold.IsFolded = true;
        await UiTestHost.WaitForAsync(() => !ToolTip.GetIsOpen(view));
        Move(fold.StartOffset);
        await Task.Delay(TimeSpan.FromMilliseconds(750), token);
        Assert.False(ToolTip.GetIsOpen(view));

        fold.IsFolded = false;
        Move(issue.StartOffset);
        await UiTestHost.WaitForAsync(() => ToolTip.GetTip(view) is TextBlock { Name: "EditorDiagnosticTipText" });
        Assert.Equal(0, editor.CaretOffset);

        void Move(int offset)
        {
            view.EnsureVisualLines();
            var point = view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)), VisualYPosition.TextMiddle)
                - view.ScrollOffset + new Vector(2, 0);
            shell.Window.MouseMove(view.TranslatePoint(point, shell.Window)!.Value);
        }
    }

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

        public Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken) =>
            Task.FromResult<ScriptDelimiterMatch?>(null);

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
