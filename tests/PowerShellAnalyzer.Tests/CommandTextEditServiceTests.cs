using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandTextEditServiceTests
{
    private readonly CommandTextEditService _service = new();

    [Fact]
    public void ReplacesCurrentTokenAtEndOfCommand()
    {
        var updated = _service.ApplyCompletion("Get-Pro", new CompletionItem("Get-Process", "Get-Process", "Get-Process"));

        Assert.Equal("Get-Process", updated.Text);
        Assert.Equal("Get-Process".Length, updated.CaretIndex);
    }

    [Fact]
    public void ReplacesOnlyTokenAfterPipeline()
    {
        var updated = _service.ApplyCompletion("Get-Service | Select-Ob", new CompletionItem("Select-Object", "Select-Object", "Select-Object"));

        Assert.Equal("Get-Service | Select-Object", updated.Text);
    }

    [Fact]
    public void UsesProvidedCursorIndex()
    {
        var updated = _service.ApplyCompletion("Get-Pro tail", new CompletionItem("Get-Process", "Get-Process", "Get-Process"), cursorIndex: "Get-Pro".Length);

        Assert.Equal("Get-Process tail", updated.Text);
    }

    [Fact]
    public void AppendsWhenTokenIsEmpty()
    {
        var updated = _service.ApplyCompletion("Get-Process | ", new CompletionItem("Select-Object", "Select-Object", "Select-Object"));

        Assert.Equal("Get-Process | Select-Object", updated.Text);
    }

    [Fact]
    public void UsesPowerShellReplacementSpanWhenProvided()
    {
        var completion = new CompletionItem("-Name", "-Name", "Name parameter", ReplacementIndex: 12, ReplacementLength: 3);

        var updated = _service.ApplyCompletion("Get-Process -Na | Select-Object", completion, cursorIndex: 15);

        Assert.Equal("Get-Process -Name | Select-Object", updated.Text);
        Assert.Equal("Get-Process -Name".Length, updated.CaretIndex);
    }

    [Theory]
    [InlineData(CompletionKind.Method, 0, "(1) | Out-String", "Substring(1) | Out-String")]
    [InlineData(CompletionKind.Method, 0, " | Out-String", "Substring( | Out-String")]
    [InlineData(CompletionKind.Method, 0, " (1)", "Substring(1)")]
    [InlineData(CompletionKind.Method, 0, " \t(1) | Out-String # keep", "Substring(1) | Out-String # keep")]
    [InlineData(CompletionKind.Method, 0, " \n(1)", "Substring( \n(1)")]
    [InlineData(CompletionKind.Method, 0, " <# boundary #> (1)", "Substring( <# boundary #> (1)")]
    [InlineData(CompletionKind.Method, -1, "(1)", "Substring((1)")]
    [InlineData(CompletionKind.Method, -1, " (1)", "Substring( (1)")]
    [InlineData(CompletionKind.Text, 0, "(1)", "Substring((1)")]
    [InlineData(CompletionKind.Text, 0, " (1)", "Substring( (1)")]
    public void ReusesAnOpenerOnTheSameLineOnlyForAnExactMethodSpan(
        CompletionKind kind, int replacementIndex, string suffix, string expected)
    {
        var item = new CompletionItem("Substring(", "Substring", "Method", replacementIndex, 3, kind);
        var updated = _service.ApplyCompletion("Sub" + suffix, item, cursorIndex: 3);

        Assert.Equal(expected, updated.Text);
        Assert.Equal("Substring(".Length, updated.CaretIndex);
    }

    [Fact]
    public void ARebasedEditorSegmentDoesNotReuseAnOpenerFromTheOldSdkSpan()
    {
        var item = new CompletionItem("Substring(", "Substring", "Method", 10, 3, CompletionKind.Method);
        var insertion = CompletionInsertion.Plan(item, start: 11, replacementLength: 3, followingCharacter: '(');

        Assert.Equal("Substring(", insertion.Text);
        Assert.Equal(11 + "Substring(".Length, insertion.CaretIndex);
    }

    [Fact]
    public void ARebasedSpanCannotReuseTheOldInvocationOperatorProof()
    {
        const string sdkText = "& './Sample With Space.ps1'";
        var item = new CompletionItem(sdkText, "Sample With Space.ps1", "Path", 2, 5, CompletionKind.ProviderItem)
        {
            ReuseExistingInvocationOperator = true
        };
        var exact = CompletionInsertion.Plan(item, start: 2, replacementLength: 5, followingCharacter: ' ');
        var rebased = CompletionInsertion.Plan(item, start: 3, replacementLength: 5, followingCharacter: ' ');

        Assert.Equal(sdkText[2..], exact.Text);
        Assert.Equal(sdkText.Length, exact.CaretIndex);
        Assert.Equal(sdkText, rebased.Text);
        Assert.Equal(3 + sdkText.Length, rebased.CaretIndex);
    }
}
