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
}
