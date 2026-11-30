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
}
