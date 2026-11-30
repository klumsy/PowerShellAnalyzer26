using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCommentHelpSdkTests
{
    [Fact]
    public async Task NativeSpansProduceHelpThatGetHelpCanRead()
    {
        const string header = "# Leave this line alone\n\n<#\n  .";
        const string synopsis = "A widget help synopsis.";
        const string description = "A widget help parameter description.";
        const string between = "\n  " + synopsis + "\n  .PARAMETER ";
        const string suffix = "\n  " + description + "\n#>\nfunction Get-PsaCommentHelp { param([string]$Widget) }";
        var draft = header + "syn" + between + "wiDget" + suffix;

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("sdk-comment-help");
        var keyword = await CompleteAsync(draft, header.Length + "syn".Length,
            "SYNOPSIS", CompletionKind.Keyword, header.Length, "syn".Length);
        draft = Insert(draft, keyword);
        var parameterStart = header.Length + keyword.CompletionText.Length + between.Length;
        var parameter = await CompleteAsync(draft, parameterStart + "wi".Length,
            "Widget", CompletionKind.Text, parameterStart, "wiDget".Length);
        draft = Insert(draft, parameter);
        Assert.Equal(header + "SYNOPSIS" + between + "Widget" + suffix, draft);

        var reader = await session.ExecuteAsync(new ExecutionRequest(
            draft + "\nGet-Help Get-PsaCommentHelp -Full | Out-String"), cancellationToken);
        var completed = new List<ExecutionCompletedEvent>();
        await foreach (var item in reader.ReadAllAsync(cancellationToken))
        {
            if (item is ExecutionCompletedEvent execution)
            {
                completed.Add(execution);
            }
        }

        var summary = Assert.Single(completed).Summary;
        Assert.Empty(summary.Errors);
        var helpText = Assert.IsType<string>(Assert.Single(summary.OutputObjects));
        Assert.Contains(synopsis, helpText);
        Assert.Contains(description, helpText);

        async Task<CompletionItem> CompleteAsync(string text, int caret, string expected,
            CompletionKind kind, int start, int length)
        {
            var match = Assert.Single(await session.CompleteAsync(text, caret, cancellationToken));
            Assert.Equal(expected, match.CompletionText);
            Assert.Equal(kind, match.Kind);
            Assert.Equal(start, match.ReplacementIndex);
            Assert.Equal(length, match.ReplacementLength);
            return match;
        }
    }

    private static string Insert(string text, CompletionItem item) =>
        text.Remove(item.ReplacementIndex, item.ReplacementLength).Insert(item.ReplacementIndex, item.CompletionText);

    [Theory]
    [InlineData("# .PARAMETER wi|Dget   \r\nparam($Widget)\r\nWrite-Output $Widget\r\nfunction Nearby($Wrong) {}")]
    [InlineData("Write-Output before\n# .PARAMETER wi|Dget   \n\nfunction Get-Test($Widget) {}")]
    [InlineData("function Get-Test {\n  ## .PARAMETER wi|Dget   \n  param($Widget)\n  function Nearby($Wrong) {}\n}")]
    [InlineData("function Get-Test($Widget) {\n  Write-Output before\n  # .PARAMETER wi|Dget   \n}")]
    [InlineData("function Get-Test($Widget) {\n  # .PARAMETER wi|Dget")]
    [InlineData("param($Widget)\nfunction Get-Test($Wrong) {}\n# .PARAMETER wi|Dget   \n")]
    [InlineData("function Outer($Wrong) {\n  if ($true) {\n    # .PARAMETER wi|Dget\n    function Inner($Widget) {}\n  }\n}")]
    public async Task UsesDeclaredParametersFromTheHelpOwnerAndLeavesOtherTextAlone(string marked)
    {
        var caret = marked.IndexOf('|');
        var text = marked.Remove(caret, 1);
        await using var session = new PowerShellSession("line-comment-help");
        var match = Assert.Single(await session.CompleteEditorAsync(text, caret, TestContext.Current.CancellationToken));
        Assert.Equal("Widget", match.CompletionText);
        Assert.Equal(CompletionKind.Text, match.Kind);
        Assert.Equal(caret - 2, match.ReplacementIndex);
        Assert.Equal("wiDget".Length, match.ReplacementLength);
        Assert.Equal(marked.Replace("wi|Dget", "Widget"), Insert(text, match));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public async Task NormalizationPreservesSdkKeywordsAndTheirOriginalOffsets(string newline)
    {
        var before = string.Join(newline, "# Separate prose", "", "  ## .NOTES", " # Keep literal #> here", "\t## .");
        var after = newline + "function Get-Test {}";
        var text = before + after;
        await using var session = new PowerShellSession("line-comment-keywords");
        var matches = await session.CompleteEditorAsync(text, before.Length, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(matches, item => item.CompletionText == "NOTES");
        Assert.Contains(matches, item => item.CompletionText == "SYNOPSIS");
        Assert.Contains(matches, item => item.CompletionText == "PARAMETER");
        Assert.All(matches, item =>
        {
            Assert.Equal(CompletionKind.Keyword, item.Kind);
            Assert.Equal(before.Length, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
            Assert.False(string.IsNullOrWhiteSpace(item.ToolTip));
        });
    }

    [Fact]
    public async Task EmptyParameterSlotOnlyOffersUndocumentedDeclaredParameters()
    {
        const string before = "# .SYNOPSIS\n# Widget help\n# .PARAMETER Widget\n# Documented already\n# .Parameter ";
        const string suffix = "  \nfunction Get-Test([string]$Widget, [int]$Count) {}";
        await using var session = new PowerShellSession("line-comment-parameters");
        var text = before + suffix;
        var caret = before.Length;
        var match = Assert.Single(await session.CompleteEditorAsync(text, caret, TestContext.Current.CancellationToken));
        Assert.Equal("Count", match.CompletionText);
        Assert.Equal(caret, match.ReplacementIndex);
        Assert.Equal(0, match.ReplacementLength);
        Assert.Equal(before + "Count" + suffix, Insert(text, match));
    }
}
