using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RuntimeErrorCaptureTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RuntimeErrorCarriesNativePositionAndSourceVersion(bool terminating, bool draft)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var statement = terminating ? "throw 'Relay timed out'" :
            "Write-Error 'Relay timed out' -ErrorId RelayUnavailable -Category ResourceUnavailable";
        var text = $"function Read-Relay {{\r\n    {statement}\r\n}}\r\nRead-Relay\r\n'after error'\r\n";
        await File.WriteAllTextAsync(files.CallerPath, draft ? "'different disk source'" : text, token);
        await using var session = new PowerShellSession("runtime-error-capture");
        var reader = await session.ExecuteAsync(new("Read relay", ExecutionKind.File, SourcePath: files.CallerPath,
            ExpectedSavedFileText: draft ? null : text, FileTextOverride: draft ? text : null), token);
        var captured = new List<ErrorReceivedEvent>();
        ExecutionSummary? summary = null;
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is ErrorReceivedEvent error) captured.Add(error);
            if (item is ExecutionCompletedEvent complete) summary = complete.Summary;
        }
        var fault = Assert.IsType<RuntimeErrorSnapshot>(Assert.Single(captured, error => error.Snapshot is not null).Snapshot);
        Assert.Contains("Relay timed out", fault.Message);
        Assert.NotEmpty(fault.ExceptionType);
        Assert.Contains("Read-Relay", fault.ScriptStack);
        Assert.Equal(terminating ? "OperationStopped" : "ResourceUnavailable", fault.Category);
        Assert.Contains(terminating ? "Relay timed out" : "RelayUnavailable", fault.ErrorId);
        var source = Assert.IsType<RuntimeErrorSource>(fault.Source);
        Assert.Equal(terminating ? (files.CallerPath, 2, 5) : (files.CallerPath, 4, 1),
            (source.FilePath, source.Line, source.Column));
        Assert.Equal(terminating ? "    " + statement : "Read-Relay", source.CapturedLine);
        Assert.Equal(RuntimeErrorSource.Fingerprint(text), source.SourceFingerprint);
        Assert.Equal(!terminating, Assert.IsType<ExecutionSummary>(summary).OutputObjects.Contains("after error"));
    }

    [Fact]
    public async Task SnapshotBudgetDoesNotTruncateTheOrdinaryErrorStream()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("runtime-error-budget");
        var reader = await session.ExecuteAsync(new("1..40 | ForEach-Object { Write-Error ('Relay ' + $_) }"), token);
        var events = new List<ErrorReceivedEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is ErrorReceivedEvent error) events.Add(error);
        }
        Assert.Equal(40, events.Count);
        Assert.All(events.Take(RuntimeErrorSnapshot.CaptureLimit), error => Assert.NotNull(error.Snapshot));
        Assert.All(events.Skip(RuntimeErrorSnapshot.CaptureLimit), error => Assert.Null(error.Snapshot));
        Assert.EndsWith("40", events[^1].Text);
    }
}
