using System.Management.Automation.Language;
using System.Reflection;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Folding;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorOutliningUiTests
{
    [AvaloniaFact]
    public async Task KeyboardTogglesTheInnermostFoldAndMenuActionsRestoreTheCaretAndKeepChoicesPerTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Documents);
        const string source = """
            # Keyboard outline demo
            #region @1 Reading sample
            function Get-Reading {
                $reading = @{
                    Station = 'North Beacon'
                    Sample = 42
                }
                $reading
            }
            #endregion

            'End of sample'
            """;
        var editor = Editor(shell);
        editor.Text = source;
        await UiTestHost.WaitForAsync(() => Folds(editor).Length == 3);
        var field = source.IndexOf("Station", StringComparison.Ordinal);
        var table = Folds(editor)[2];
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = field;
        Press(shell, Key.J, PhysicalKey.J, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(4, Assert.Single(FoldedLines(editor)));
        Assert.Equal(table.StartOffset, editor.CaretOffset);
        Assert.Equal(source, editor.Text);
        Press(shell, Key.J, PhysicalKey.J, RawInputModifiers.Meta | RawInputModifiers.Shift);
        Assert.Empty(FoldedLines(editor));

        // Collapsing from inside a nested block leaves the caret at a visible boundary.
        editor.CaretOffset = field;
        InvokeMenu("CollapseEditorFoldsMenuItem");
        Assert.Equal(new[] { 2, 3, 4 }, FoldedLines(editor));
        Assert.Equal(Folds(editor)[0].StartOffset, editor.CaretOffset);
        await UiTestHost.WaitForAsync(() => IsLineVisible(editor, 2) && !IsLineVisible(editor, 5));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-folding-commands.png", shell.ContentRoot)));

        vm.NewDocumentCommand.Execute(null);
        var second = vm.SelectedDocument!;
        Assert.NotSame(first, second);
        second.Text = source;
        await UiTestHost.WaitForAsync(() => Folds(Editor(shell)).Length == 3 && second.Outline?.Revision == second.TextRevision);
        Assert.Empty(FoldedLines(Editor(shell)));
        vm.SelectedDocument = first;
        await UiTestHost.WaitForAsync(() => Folds(Editor(shell)).Length == 3 && FoldedLines(Editor(shell)).Length == 3);
        editor = Editor(shell);
        Assert.Equal(new[] { 2, 3, 4 }, FoldedLines(editor));
        var caret = editor.CaretOffset;
        InvokeMenu("ExpandEditorFoldsMenuItem");
        Assert.Empty(FoldedLines(editor));
        Assert.Equal(caret, editor.CaretOffset);
        Assert.Equal(source, first.Text);

        var command = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        Assert.True(command.Focus());
        Press(shell, Key.J, PhysicalKey.J, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(command.IsFocused);
        Assert.Empty(FoldedLines(editor));

        void InvokeMenu(string name) => shell.Window.FindControl<MenuItem>(name)!
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    [AvaloniaFact]
    public async Task SearchWrapsFromTheFirstCharacterAndRevealsAFoldedMatch()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var editor = Editor(shell);
        editor.Text = """
            A
            #region Hidden
            a
            #endregion
            """;
        await UiTestHost.WaitForAsync(() => Folds(editor).Length == 1);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = 0;
        var hiddenMatch = editor.Document.GetLineByNumber(3).Offset;
        await ToggleFoldAsync(shell, editor, 2);
        await UiTestHost.WaitForAsync(() => !IsLineVisible(editor, 3));

        Assert.True(editor.TextArea.Focus());
        Press(shell, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(UiTestHost.FindRequiredDescendant<Border>(shell.Window, "FindReplacePanel").IsVisible,
            "Ctrl+F did not open the workbench Find panel.");
        var find = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "FindTextBox");
        await UiTestHost.WaitForAsync(() => find.IsFocused);
        shell.Window.KeyTextInput("a");
        ClickFind("FindNextButton");
        Assert.Equal((0, "A"), (editor.SelectionStart, editor.SelectedText));
        ClickFind("FindPreviousButton");
        Assert.Equal((hiddenMatch, "a"), (editor.SelectionStart, editor.SelectedText));
        await UiTestHost.WaitForAsync(() => IsLineVisible(editor, 3));
        ClickFind("FindNextButton");
        Assert.Equal((0, "A"), (editor.SelectionStart, editor.SelectedText));

        void ClickFind(string name) => UiTestHost.FindRequiredDescendant<Button>(shell.Window, name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaFact]
    public async Task GutterFoldsBlocksAndHotkeyRegionsAndKeepsCollapseChoicesThroughIncompleteTyping()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Editor(shell);
        editor.Text = """
            # Click the gutter to fold either kind of section.
            #region @1 Preview message
            'region-ran-from-collapsed-editor'
            #endregion

            function Get-Preview {
                $config = @{
                    Name = 'PowerShell'
                }
                $config.Name
            }

            'not-part-of-the-region'
            """;

        await UiTestHost.WaitForAsync(() => Folds(editor).Length == 3);
        Assert.Equal("Parse succeeded.", document.ParseSummary);
        await ToggleFoldAsync(shell, editor, 2);
        await ToggleFoldAsync(shell, editor, 6);
        await UiTestHost.WaitForAsync(() => IsLineVisible(editor, 13) && !IsLineVisible(editor, 3) && !IsLineVisible(editor, 7));
        Assert.Equal(new[] { "#region @1 Preview message", "{...}" },
            Folds(editor).Where(fold => fold.IsFolded).Select(fold => fold.Title));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "powershell-native-outlining.png", shell.ContentRoot)));

        Assert.True(editor.TextArea.Focus());
        Press(shell, Key.D1, PhysicalKey.Digit1, RawInputModifiers.Control);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
            runspace.ConsoleTranscript.Contains("region-ran-from-collapsed-editor", StringComparison.Ordinal));
        Assert.DoesNotContain("not-part-of-the-region", runspace.ConsoleTranscript);

        var complete = editor.Text;
        // A transient unterminated string swallows both openers. Their controls must disappear,
        // but when the quote is removed the user's two collapse choices must come back.
        editor.CaretOffset = 0;
        shell.Window.KeyTextInput("\"");
        Assert.Equal("\"" + complete, editor.Text);
        await UiTestHost.WaitForAsync(() => Folds(editor).Length == 0);
        Assert.NotEmpty(document.ParseIssues);
        shell.ViewModel.NewDocumentCommand.Execute(null);
        Assert.NotSame(document, shell.ViewModel.SelectedDocument);
        await UiTestHost.WaitForAsync(() => Editor(shell).Text == string.Empty);
        shell.ViewModel.SelectedDocument = document;
        await UiTestHost.WaitForAsync(() => Editor(shell).Text == "\"" + complete);
        editor = Editor(shell);
        Assert.True(editor.TextArea.Focus());
        Assert.Equal(1, editor.CaretOffset);
        Press(shell, Key.Back, PhysicalKey.Backspace);
        Assert.Equal(complete, editor.Text);
        await UiTestHost.WaitForAsync(() => Folds(editor).Length == 3);
        Assert.Equal(new[] { 2, 6 }, FoldedLines(editor));

        var beforeEdit = Folds(editor);
        editor.Document.Insert(0, "# inserted line\n");
        await UiTestHost.WaitForAsync(() => document.Outline?.Revision == document.TextRevision);
        Assert.Equal(beforeEdit, Folds(editor));
        Assert.Equal(new[] { 3, 7 }, FoldedLines(editor));
    }

    [AvaloniaFact]
    public async Task AutoParseShowsSyntaxOnlyDiagnosticsButDoesNotProbeDependencies()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Editor(shell);
        var missingAssembly = $"PsaAutoParseProbe{Guid.NewGuid():N}";
        var callbacks = 0;
        Assembly? Resolve(AssemblyLoadContext _, AssemblyName name)
        {
            if (name.Name == missingAssembly) Interlocked.Increment(ref callbacks);
            return null;
        }

        var context = AssemblyLoadContext.GetLoadContext(typeof(Parser).Assembly)!;
        context.Resolving += Resolve;
        try
        {
            editor.Text = "using module './Unloaded.psm1'\n#region @1 Live body\nfunction Test-Sample {\n    Write-Output @\n}\n#endregion";
            await UiTestHost.WaitForAsync(() => document.ParseSummary == "Syntax only: 1 parse issue. Dependencies not resolved.");
            var issue = Assert.Single(document.ParseIssues);
            Assert.Equal(4, issue.Line);
            Assert.Equal(editor.Text.IndexOf("@\n}", StringComparison.Ordinal), issue.StartOffset);
            await UiTestHost.WaitForAsync(() => Folds(editor).Length == 2);
            Assert.Equal(document.TextRevision, document.Outline?.Revision);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-dependency-syntax-only.png", shell.ContentRoot)));

            editor.Text = $"[PsaProbe.Type, {missingAssembly}]";
            await UiTestHost.WaitForAsync(() => document.ParseSummary.StartsWith("Auto Parse skipped", StringComparison.Ordinal));
            Assert.Equal(0, Volatile.Read(ref callbacks));
            Assert.Empty(document.ParseIssues);
            Assert.NotEqual(document.TextRevision, document.Outline?.Revision);

            await shell.ViewModel.ParseDocumentCommand.ExecuteAsync(null);
            Assert.True(Volatile.Read(ref callbacks) > 0);
        }
        finally
        {
            context.Resolving -= Resolve;
        }
    }

    [AvaloniaFact]
    public async Task TypingInADependencyBearingDocumentDoesNotProbeAnAssembly()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Editor(shell);
        var missingAssembly = $"PsaTypingProbe{Guid.NewGuid():N}";
        var callbacks = 0;
        Assembly? Resolve(AssemblyLoadContext _, AssemblyName name)
        {
            if (name.Name == missingAssembly) Interlocked.Increment(ref callbacks);
            return null;
        }

        var context = AssemblyLoadContext.GetLoadContext(typeof(Parser).Assembly)!;
        context.Resolving += Resolve;
        try
        {
            editor.Text = $"[PsaProbe.Type, {missingAssembly}]\nGet-Proces";
            editor.CaretOffset = editor.Text.Length;
            Assert.True(editor.TextArea.Focus());
            shell.Window.KeyTextInput("s");
            await UiTestHost.WaitForAsync(() => document.Text.EndsWith("Get-Process", StringComparison.Ordinal) &&
                document.ParseSummary.StartsWith("Auto Parse skipped", StringComparison.Ordinal));
            Assert.Equal(0, Volatile.Read(ref callbacks));
        }
        finally
        {
            context.Resolving -= Resolve;
        }
    }

    [AvaloniaFact]
    public async Task AutoParseOffDoesNotProbeAssemblyResolutionAndF8RefreshesTheOutline()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var editor = Editor(shell);
        var assemblyName = $"PsaAbsentOutlineAssembly{Guid.NewGuid():N}";
        var callbacks = 0;
        Assembly? Resolve(AssemblyLoadContext _, AssemblyName assembly)
        {
            if (assembly.Name == assemblyName)
            {
                Interlocked.Increment(ref callbacks);
            }
            return null;
        }

        var context = AssemblyLoadContext.GetLoadContext(typeof(Parser).Assembly)!;
        context.Resolving += Resolve;
        try
        {
            editor.Text = $$"""
                [PsaAbsent.Type, {{assemblyName}}]
                #region @1 example
                function Get-Example {
                    42
                }
                #endregion
                """;
            Assert.Equal("Waiting to parse...", document.ParseSummary);
            vm.AutoParse = false;
            editor.Document.Insert(editor.Document.TextLength, "\n");
            // Give a wrongly queued automatic parse time to run past its debounce.
            await Task.Delay(TimeSpan.FromMilliseconds(700), TestContext.Current.CancellationToken);
            Assert.Equal(0, Volatile.Read(ref callbacks));
            Assert.NotEqual(document.TextRevision, document.Outline?.Revision);
            Assert.Empty(Folds(editor));

            Assert.True(editor.TextArea.Focus());
            Press(shell, Key.F8, PhysicalKey.F8);
            await Assert.IsAssignableFrom<Task>(vm.ParseDocumentCommand.ExecutionTask);
            Assert.True(Volatile.Read(ref callbacks) > 0); // Positive control: F8 uses the default SDK parser.
            Assert.Equal(document.TextRevision, document.Outline?.Revision);
            Assert.Equal(new[] { "#region @1 example", "{...}" }, Folds(editor).Select(fold => fold.Title));
            editor.Document.Insert(editor.Document.TextLength, "# change after F8");
            shell.Window.FindControl<MenuItem>("CollapseEditorFoldsMenuItem")!
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Empty(FoldedLines(editor));
            Assert.NotEqual(document.TextRevision, document.Outline?.Revision);
        }
        finally
        {
            context.Resolving -= Resolve;
        }
    }

    [AvaloniaFact]
    public async Task ParseIssueNavigationOpensOnlyContainingFoldsAndRevealsItsLine()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = Editor(shell);
        editor.Text = """
            #region Diagnostics
            if ($true) {
                Write-Output @
            }
            if ($false) {
                'leave this folded'
            }
            #endregion
            """;

        await UiTestHost.WaitForAsync(() => document.HasParseIssues && Folds(editor).Length == 3);
        var issue = Assert.Single(document.ParseIssues);
        editor.CaretOffset = issue.StartOffset;
        await ToggleFoldAsync(shell, editor, 2);
        await ToggleFoldAsync(shell, editor, 5);
        await ToggleFoldAsync(shell, editor, 1);
        Assert.Equal(new[] { 1, 2, 5 }, FoldedLines(editor));
        Assert.Equal(issue.StartOffset, editor.CaretOffset);

        var next = UiTestHost.FindRequiredDescendant<Button>(shell.Window, "NextParseIssueButton");
        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(issue.StartOffset, editor.CaretOffset);
        Assert.Same(issue, document.ActiveParseIssue);
        Assert.Equal(5, Assert.Single(FoldedLines(editor)));
        await UiTestHost.WaitForAsync(() => IsLineVisible(editor, 3) && !IsLineVisible(editor, 6));
    }

    [AvaloniaFact]
    public async Task DebuggerStopRevealsSameCaretWithoutUnfoldingUnrelatedCode()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        var editor = Editor(shell);
        editor.Text = """
            #region Stop inside a block
            if ($true) {
                Write-Output 'debugger-stop'
            }
            if ($false) {
                Write-Output 'unrelated'
            }
            #endregion
            """;

        await UiTestHost.WaitForAsync(() => Folds(editor).Length == 3);
        var target = editor.Text.IndexOf("Write-Output", StringComparison.Ordinal);
        editor.CaretOffset = target;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        Assert.Contains(3, document.BreakpointLines);
        await ToggleFoldAsync(shell, editor, 2);
        await ToggleFoldAsync(shell, editor, 5);
        await ToggleFoldAsync(shell, editor, 1);
        Assert.Equal(target, document.CaretOffset);
        Assert.Equal(new[] { 1, 2, 5 }, FoldedLines(editor));

        try
        {
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 3 &&
                IsLineVisible(editor, 3));
            Assert.Equal(target, editor.CaretOffset);
            Assert.Equal(5, Assert.Single(FoldedLines(editor)));
            Assert.False(IsLineVisible(editor, 6));
        }
        finally
        {
            if (runspace.IsDebuggerStopped)
            {
                await vm.ContinueDebugCommand.ExecuteAsync(null);
            }
        }

        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    private static TextEditor Editor(UiShellHandle shell) => UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");

    private static FoldingMargin Margin(TextEditor editor) => Assert.Single(editor.TextArea.LeftMargins.OfType<FoldingMargin>());

    private static FoldingSection[] Folds(TextEditor editor) => Margin(editor).FoldingManager.AllFoldings.ToArray();

    private static int[] FoldedLines(TextEditor editor) => Folds(editor).Where(fold => fold.IsFolded)
        .Select(fold => editor.Document.GetLineByOffset(fold.StartOffset).LineNumber).ToArray();

    private static bool IsLineVisible(TextEditor editor, int line) => editor.TextArea.TextView is { VisualLinesValid: true } view &&
        view.VisualLines.Any(visual => visual.FirstDocumentLine.LineNumber == line);

    private static async Task ToggleFoldAsync(UiShellHandle shell, TextEditor editor, int line)
    {
        var margin = Margin(editor);
        var view = editor.TextArea.TextView;
        var fold = Assert.Single(Folds(editor), section => editor.Document.GetLineByOffset(section.StartOffset).LineNumber == line);
        await UiTestHost.WaitForAsync(() => IsLineVisible(editor, line));
        var visual = view.GetVisualLine(line);
        var point = margin.TranslatePoint(new Point(margin.Bounds.Width / 2,
            visual.VisualTop + visual.Height / 2 - view.VerticalOffset), shell.Window);
        Assert.NotNull(point);
        var wasFolded = fold.IsFolded;
        shell.Window.MouseDown(point.Value, MouseButton.Left);
        shell.Window.MouseUp(point.Value, MouseButton.Left);
        Assert.NotEqual(wasFolded, fold.IsFolded);
    }

    private static void Press(UiShellHandle shell, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None) => shell.Window.KeyPress(key, modifiers, physicalKey, null);
}
