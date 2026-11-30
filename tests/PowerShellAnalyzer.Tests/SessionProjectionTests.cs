using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class SessionProjectionTests
{
    [Fact]
    public void StoresOutputObjects()
    {
        var projection = new SessionProjection();

        projection.Apply(new OutputReceivedEvent("alpha", 42, DateTimeOffset.UtcNow));

        Assert.Single(projection.OutputObjects, 42);
    }

    [Fact]
    public void AppendsConsoleAndErrorText()
    {
        var projection = new SessionProjection();

        projection.Apply(new ConsoleTextReceivedEvent("table-row", DateTimeOffset.UtcNow));
        projection.Apply(new ErrorReceivedEvent("badness", DateTimeOffset.UtcNow));

        Assert.Contains("table-row", projection.ConsoleText, StringComparison.Ordinal);
        Assert.Contains("badness", projection.ConsoleText, StringComparison.Ordinal);
        Assert.Contains("badness", projection.Errors, StringComparer.Ordinal);
    }

    [Fact]
    public void TracksLatestProgress()
    {
        var projection = new SessionProjection();
        var first = new ProgressUpdate(1, "Build", "phase-1", 10, 5);
        var second = new ProgressUpdate(1, "Build", "phase-2", 50, 2);

        projection.Apply(new ProgressUpdatedEvent(first, DateTimeOffset.UtcNow));
        projection.Apply(new ProgressUpdatedEvent(second, DateTimeOffset.UtcNow));

        Assert.Equal(second, projection.LastProgress);

        var child = new ProgressUpdate(2, "Child", "Waiting", -1, -1);
        projection.Apply(new ProgressUpdatedEvent(child, DateTimeOffset.UtcNow));
        Assert.Equal(child, projection.LastProgress);
        projection.Apply(new ProgressUpdatedEvent(child with { IsCompleted = true }, DateTimeOffset.UtcNow));
        Assert.Equal(second, projection.LastProgress);
        projection.Apply(new ExecutionCompletedEvent(new ExecutionSummary("Build", false, [], []), DateTimeOffset.UtcNow));
        Assert.Null(projection.LastProgress);
    }

    [Fact]
    public void KeepsAllEventsInOrder()
    {
        var projection = new SessionProjection();
        var started = new ExecutionStartedEvent("Get-Process", DateTimeOffset.UtcNow);
        var warning = new WarningReceivedEvent("careful", DateTimeOffset.UtcNow.AddSeconds(1));
        var completed = new ExecutionCompletedEvent(new ExecutionSummary("Get-Process", false, [], []), DateTimeOffset.UtcNow.AddSeconds(2));

        projection.Apply(started);
        projection.Apply(warning);
        projection.Apply(completed);

        Assert.Collection(
            projection.Events,
            item => Assert.Same(started, item),
            item => Assert.Same(warning, item),
            item => Assert.Same(completed, item));
    }
}
