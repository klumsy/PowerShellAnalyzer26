using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandTextEditServiceTests
{
    private readonly CommandTextEditService _service = new();

    [Fact]
    public void ReplacesCurrentTokenAtEndOfCommand()
    {
        var updated = _service.ApplyCompletion("Get-Pro", "Get-Process");

        Assert.Equal("Get-Process", updated);
    }

    [Fact]
    public void ReplacesOnlyTokenAfterPipeline()
    {
        var updated = _service.ApplyCompletion("Get-Service | Select-Ob", "Select-Object");

        Assert.Equal("Get-Service | Select-Object", updated);
    }

    [Fact]
    public void UsesProvidedCursorIndex()
    {
        var updated = _service.ApplyCompletion("Get-Pro tail", "Get-Process", cursorIndex: "Get-Pro".Length);

        Assert.Equal("Get-Process tail", updated);
    }

    [Fact]
    public void AppendsWhenTokenIsEmpty()
    {
        var updated = _service.ApplyCompletion("Get-Process | ", "Select-Object");

        Assert.Equal("Get-Process | Select-Object", updated);
    }
}
