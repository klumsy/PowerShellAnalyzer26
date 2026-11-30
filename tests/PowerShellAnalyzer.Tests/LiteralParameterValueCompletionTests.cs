using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
