using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class LiteralParameterValueCompletionTests
{
    private const string Declaration = """
        function Get-PsaPriceLabel {
            [CmdletBinding()]
            param([ValidateSet('Cost $5', 'Cost $9', 'A "quote"', 'Code `42')][string]$Label)
            $Label
        }
        """;

    [AvaloniaTheory]
    [InlineData(true, " ", "pro")]
    [InlineData(false, ":", "pro")]
    [InlineData(true, " ", "")]
    [InlineData(false, " ", "")]
    public async Task TrailingSpaceValueIsDistinguishableAndTabPreservesIt(bool inEditor, string separator, string prefix)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1000;
        shell.Window.Height = 650;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        const string definition = """
            function Get-PsaEnvironment {
                [CmdletBinding()] param([ValidateSet('prod','prod ')][string]$Value)
                $Value
            }
            """;
        await RunAsync(runspace.Session, definition);
        var before = "Get-PsaEnvironment -Value" + separator;
        var empty = prefix.Length == 0;
        var suffix = empty ? " | Write-Output # keep" : " -ErrorAction Stop # keep";
        var draft = before + prefix + suffix;
        var caret = before.Length + prefix.Length;
        var expected = before + "'prod '" + suffix;
        var expectedCaret = before.Length + "'prod '".Length;
        var rows = await runspace.Session.CompleteAsync(draft, caret, Token);
        // The workbench can query providers in its runspace while this direct SDK probe runs.
        await using (var nativeSession = new PowerShellSession("literal-parameter-value-sdk-witness"))
        {
            await RunAsync(nativeSession, definition);
            using var engine = System.Management.Automation.PowerShell.Create();
            engine.Runspace = nativeSession.NativeRunspace;
            var native = System.Management.Automation.CommandCompletion.CompleteInput(draft, caret, options: null, engine);
            Assert.Equal(native.CompletionMatches.Select(row => new CompletionItem(row.CompletionText, row.ListItemText, row.ToolTip,
                    native.ReplacementIndex, native.ReplacementLength, (CompletionKind)row.ResultType)),
                rows.Select(row => row with { VerifiedParameterValueInsertion = null }));
        }
        Assert.Equal(["prod", "prod "], rows.Select(row => row.CompletionText));
        Assert.Equal(["prod", "prod "], rows.Select(row => row.ListItemText));
        Assert.All(rows, row =>
        {
            Assert.Equal(before.Length, row.ReplacementIndex);
            Assert.Equal(prefix.Length, row.ReplacementLength);
            Assert.Equal(CompletionKind.ParameterValue, row.Kind);
        });

        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var document = Assert.Single(shell.ViewModel.Documents);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var initialText = empty ? draft.Remove(caret - 1, 1) : draft;
        var initialCaret = empty ? caret - 1 : caret;
        if (inEditor)
        {
            document.Text = initialText;
            document.CaretOffset = initialCaret;
            Assert.True(view.FocusEditor());
        }
        else
        {
            Assert.True(command.Focus());
            command.Text = initialText;
            command.CaretIndex = initialCaret;
        }

        if (empty)
        {
            shell.Window.KeyTextInput(" ");
        }
        else
        {
            RequestCompletion(shell);
        }
        await UiTestHost.WaitForAsync(() => (inEditor ? view.IsCompletionWindowOpen : popup.IsOpen) &&
            shell.Window.GetVisualDescendants().OfType<CompletionCandidateRow>().Count(row => row.Bounds.Width > 0) == 2);
        var labels = shell.Window.GetVisualDescendants().OfType<CompletionCandidateRow>().Where(row => row.Bounds.Width > 0)
            .Select(row => row.GetVisualDescendants().OfType<TextBlock>().First().Text).ToArray();
        Assert.Equal(rows.Select(row => row.CompletionText), inEditor ? view.VisibleCompletionItems :
            runspace.CommandSuggestions.Select(row => row.CompletionText));
        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window)
            .FindControl<TextBlock>("CandidateDetails")!.Text;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window,
            $"{(inEditor ? "editor" : "repl")}-completion-value-whitespace{(empty ? "-empty" : "")}.png", shell.ContentRoot)));
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        var accepted = inEditor ? document.Text : command.Text;
        Assert.Equal(expected, accepted);
        Assert.Equal(expectedCaret, inEditor ? editor.CaretOffset : command.CaretIndex);
        Assert.False(inEditor ? view.IsCompletionWindowOpen : popup.IsOpen);
        Assert.Equal("prod", labels[0]);
        Assert.Equal("prod\u2420", labels[1]);
        Assert.Contains("prod\u2420", details);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal("prod ", Assert.Single(await RunAsync(runspace.Session, accepted!)));
    }

    [Fact]
    public async Task QuotedCustomAndOccupiedEdgeWhitespaceKeepTheirOriginalEdits()
    {
        await using var session = new PowerShellSession("edge-whitespace-authority");
        await RunAsync(session, """
            function Get-PsaEdgeWhitespace { param([ValidateSet('prod','prod ')][string]$Value) }
            function Get-PsaCustomWhitespace { param([string]$Value) }
            Register-ArgumentCompleter -CommandName Get-PsaCustomWhitespace -ParameterName Value -ScriptBlock {
                [System.Management.Automation.CompletionResult]::new('prod ', 'prod ', 'ParameterValue', 'prod ')
            }
            """);

        foreach (var (marked, expectedText) in new[]
        {
            ("Get-PsaEdgeWhitespace -Value 'pro^'", "'prod '"),
            ("Get-PsaEdgeWhitespace -Value ^ prod", "prod "),
            ("Get-PsaCustomWhitespace -Value pro^", "prod ")
        })
        {
            var caret = marked.IndexOf('^');
            var source = marked.Remove(caret, 1);
            var console = await session.CompleteAsync(source, caret, Token);
            Assert.Equal(console, await session.CompleteEditorAsync(source, caret, Token));
            var row = Assert.Single(console, item => item.ListItemText == "prod ");
            Assert.Equal(expectedText, row.CompletionText);
            Assert.Null(row.VerifiedParameterValueInsertion);
        }
    }

    [AvaloniaTheory]
    [InlineData(" ", "Co", "Cost $5", "\"Cost `$5\"")]
    [InlineData(":", "A ", "A \"quote\"", "\"A `\"quote`\"\"")]
    [InlineData(" ", "Code ", "Code `42", "\"Code ``42\"")]
    public async Task TabInsertsAValidLiteralOnBothSurfacesWithoutChangingTheRawSdkRows(
        string separator, string prefix, string value, string escaped)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await RunAsync(runspace.Session, Declaration);
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string suffix = " -ErrorAction Stop # keep";
        var before = "Get-PsaPriceLabel -Label" + separator;
        var token = "\"" + prefix + "\"";
        var draft = before + token + suffix;
        var caret = before.Length + token.Length - 1;
        var expected = before + escaped + suffix;
        var expectedCaret = before.Length + escaped.Length;
        var sdk = await runspace.Session.CompleteAsync(draft, caret, Token);
        var candidate = Assert.Single(sdk, item => item.ListItemText == value);
        Assert.Equal(CompletionKind.ParameterValue, candidate.Kind);
        Assert.Equal("\"" + value + "\"", candidate.CompletionText);
        Assert.Equal(before.Length, candidate.ReplacementIndex);
        Assert.Equal(token.Length, candidate.ReplacementLength);
        var row = sdk.ToList().IndexOf(candidate);

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(sdk.Select(item => item.CompletionText), view.VisibleCompletionItems);
        AcceptTab(shell, row);
        Assert.Equal(expected, document.Text);
        Assert.Equal(expectedCaret, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        if (prefix == "Co")
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-literal-parameter-value.png", shell.ContentRoot)));
        }

        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        Assert.True(command.Focus());
        command.Text = draft;
        command.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(sdk, runspace.CommandSuggestions.Select(item => item.Item));
        AcceptTab(shell, row);
        Assert.Equal(expected, command.Text);
        Assert.Equal(expectedCaret, command.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal(value, Assert.Single(await RunAsync(runspace.Session, command.Text)));
    }

    [Fact]
    public async Task DoesNotReinterpretCustomRowsOrClaimValuesWhenAnUnsavedFunctionCouldBind()
    {
        await using var session = new PowerShellSession("literal-parameter-values");
        await RunAsync(session, Declaration + "\n" + """
            function Invoke-PsaCustom { param($Value) }
            Register-ArgumentCompleter -CommandName Invoke-PsaCustom -ParameterName Value -ScriptBlock {
                [System.Management.Automation.CompletionResult]::new('"Cost $5"', 'Cost $5', 'ParameterValue', 'Cost $5')
            }
            """);

        const string custom = "Invoke-PsaCustom -Value \"Co\"";
        var customRows = await session.CompleteEditorAsync(custom, custom.Length - 1, Token);
        var customRow = Assert.Single(customRows, item => item.CompletionText == "\"Cost $5\"");
        Assert.Null(customRow.VerifiedParameterValueInsertion);

        const string shadow = "function Get-PsaPriceLabel { param([ValidateSet('Cost $7')]$Label) }; Get-PsaPriceLabel -Label \"Co\"";
        var native = await session.CompleteAsync(shadow, shadow.Length - 1, Token);
        var editor = await session.CompleteEditorAsync(shadow, shadow.Length - 1, Token);
        var draftRow = Assert.Single(editor);
        Assert.Equal("\"Cost $7\"", draftRow.CompletionText);
        Assert.Null(draftRow.VerifiedParameterValueInsertion);
        Assert.Equal(native, editor);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<object?>> RunAsync(IPowerShellSession session, string source)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(source), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed)
            {
                summary = completed.Summary;
            }
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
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
