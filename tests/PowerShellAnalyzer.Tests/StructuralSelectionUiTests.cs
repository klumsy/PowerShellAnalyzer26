using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuralSelectionUiTests
{
    [AvaloniaFact]
    public async Task ParagraphShortcutAndMenuSelectBeforeAnExplicitRun()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var window = shell.Window;
        var document = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        const string paragraph = "$report = @'\r\nHarbor\r\n\r\nReady\n'@\r\n$report";
        var source = "'not before'\r\n\r\n" + paragraph + "\r\n\r\n'not after'";
        document.Text = source;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        var revision = document.TextRevision;
        editor.CaretOffset = source.IndexOf("Ready", StringComparison.Ordinal);
        Press(window, Key.A, PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => editor.SelectedText == paragraph);

        editor.Select(editor.CaretOffset, 0);
        var editMenu = window.FindControl<MenuItem>("SelectParagraphMenuItem")!.Parent as MenuItem;
        Assert.NotNull(editMenu);
        Click(window, editMenu);
        var selectParagraph = window.FindControl<MenuItem>("SelectParagraphMenuItem")!;
        await UiTestHost.WaitForAsync(() => editMenu.IsSubMenuOpen && selectParagraph.Bounds.Width > 0 && TopLevel.GetTopLevel(selectParagraph) is not null);
        Click(TopLevel.GetTopLevel(selectParagraph)!, selectParagraph);
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.SelectedText == paragraph);
        Assert.Equal(revision, document.TextRevision);
        Assert.Empty(runspace.TranscriptBlocks.Where(block => block.HasCommandText));

        Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        Assert.Contains("Harbor", Assert.Single(runspace.ResultRows)!.ToString());
        Assert.Equal(paragraph, runspace.LastExecutionScriptText);
    }

    [AvaloniaFact]
    public async Task SplitEditorGrowsOnlyTheFocusedSelectionThenRestoresItsOriginalDirection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1140;
        window.Height = 710;
        var document = Assert.Single(shell.ViewModel.Documents);
        const string pipeline = "$ship.ToUpper() | Write-Output";
        var region = "#region @1 Harbor report\n$ship = 'Tern'\n" + pipeline + "\n#endregion";
        var source = region + "\n\n#region @2 Inspect the report\n[pscustomobject]@{\n    Ship = $ship\n    Berth = 6\n}\n#endregion\n";
        var primary = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        document.Text = source;
        await UiTestHost.WaitForAsync(() => primary.Text == source && document.Outline is { } outline && outline.Revision == document.TextRevision);
        primary.CaretOffset = 3;
        Assert.True(primary.TextArea.Focus());
        Press(window, Key.Oem5, PhysicalKey.Backslash, RawInputModifiers.Control | RawInputModifiers.Alt);
        var secondary = Assert.Single(window.GetVisualDescendants().OfType<TextEditor>(), editor => editor != primary && editor.Document == primary.Document);
        await UiTestHost.WaitForAsync(() => secondary.TextArea.IsFocused);
        var start = source.IndexOf(pipeline, StringComparison.Ordinal);
        secondary.CaretOffset = start;
        secondary.TextArea.Selection = Selection.Create(secondary.TextArea, start + 3, start);
        var revision = document.TextRevision;
        var gesture = OperatingSystem.IsMacOS()
            ? RawInputModifiers.Control | RawInputModifiers.Meta | RawInputModifiers.Shift
            : RawInputModifiers.Alt | RawInputModifiers.Shift;
        var advertised = window.FindControl<MenuItem>("ExpandSelectionMenuItem")!.InputGesture;
        Assert.Equal(OperatingSystem.IsMacOS() ? KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift : KeyModifiers.Alt | KeyModifiers.Shift,
            advertised!.KeyModifiers);

        Press(window, Key.Right, PhysicalKey.ArrowRight, gesture);
        await UiTestHost.WaitForAsync(() => secondary.SelectedText == "$ship");
        Press(window, Key.Right, PhysicalKey.ArrowRight, gesture);
        await UiTestHost.WaitForAsync(() => secondary.SelectedText == "$ship.ToUpper()");
        Press(window, Key.Right, PhysicalKey.ArrowRight, gesture);
        await UiTestHost.WaitForAsync(() => secondary.SelectedText == pipeline);
        Assert.Equal(start, secondary.CaretOffset);
        Assert.Equal(3, primary.CaretOffset);
        Assert.Equal(0, primary.SelectionLength);
        Assert.Equal(revision, document.TextRevision);
        Assert.Empty(shell.ViewModel.SelectedRunspace!.TranscriptBlocks.Where(block => block.HasCommandText));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-structural-selection-split.png", shell.ContentRoot)));

        Press(window, Key.Right, PhysicalKey.ArrowRight, gesture);
        await UiTestHost.WaitForAsync(() => secondary.SelectedText == region);
        for (var index = 0; index < 4; index++) Press(window, Key.Left, PhysicalKey.ArrowLeft, gesture);
        Assert.Equal("$sh", secondary.SelectedText);
        Assert.Equal(start, secondary.CaretOffset);
        Assert.Equal(start + 3, secondary.Document.GetOffset(secondary.TextArea.Selection.StartPosition.Location));
        Assert.Equal(3, primary.CaretOffset);

        secondary.CaretOffset = start + 1;
        secondary.Select(start + 1, 0);
        Press(window, Key.Left, PhysicalKey.ArrowLeft, gesture);
        Assert.Equal(start + 1, secondary.CaretOffset);
        Assert.Equal(0, secondary.SelectionLength);
    }

    [AvaloniaTheory]
    [InlineData("caret")]
    [InlineData("escape")]
    [InlineData("edit")]
    public async Task ADelayedParseCannotReplaceANewerSelection(string action)
    {
        var parser = new DelayedParser();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices:
            services => services.AddSingleton<IScriptParseService>(parser));
        var window = shell.Window;
        var document = Assert.Single(shell.ViewModel.Documents);
        const string source = "$ship = 'Tern'";
        document.Text = source;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = 2;
        var view = editor.FindAncestorOfType<DocumentEditorView>()!;
        var pending = view.SelectStructuralSourceAsync(StructuralSelectionAction.Expand);
        Assert.False(pending.IsCompleted);

        if (action == "caret")
        {
            editor.CaretOffset = 1;
            editor.CaretOffset = 2;
        }
        else if (action == "escape") Press(window, Key.Escape, PhysicalKey.Escape);
        else
        {
            editor.Document.Insert(source.Length, " ");
            editor.Document.Remove(source.Length, 1);
        }
        Assert.True(parser.Token.IsCancellationRequested);
        parser.Reply.SetResult([new(0, 5), new(0, source.Length)]);
        await pending;
        Assert.Equal(source, editor.Text);
        Assert.Equal(2, editor.CaretOffset);
        Assert.Equal(0, editor.SelectionLength);
    }

    private sealed class DelayedParser : IScriptParseService
    {
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource<IReadOnlyList<ScriptSelectionRange>> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken) =>
            Task.FromResult(new ScriptParseResult([], [], false));

        public Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken) =>
            Task.FromResult<ScriptDelimiterMatch?>(null);

        public Task<IReadOnlyList<ScriptSelectionRange>> GetSelectionExpansionAsync(string source, ScriptSelectionRange seed, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            return Reply.Task;
        }
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(TopLevel window, Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }
}
