using System.Management.Automation;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultPropertyReviewTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Fixture = """
        $global:reviewGetterReads = 0
        $global:reviewA = [pscustomobject]@{ Name = 'Alder'; State = 'Ready'; Signal = 10; Limit = [int]5; Type = 'Relay'; Nested = @{ Link = 3 }; OnlyA = 'extra' }
        $global:reviewB = [pscustomobject]@{ Name = 'Pier'; State = 'Ready'; Signal = 20; Limit = [long]5; Type = 'Relay'; Nested = @{ Link = 7 } }
        $global:reviewC = [pscustomobject]@{ Name = 'Summit'; State = 'Ready'; Signal = 30 }
        foreach ($target in @($reviewA, $reviewB)) {
            $target | Add-Member -MemberType ScriptProperty -Name Health -Value { $global:reviewGetterReads++; 'Computed' }
        }
        $reviewA; $reviewB; $reviewA; $reviewC
        """;

    [Fact]
    public async Task SharedReviewUpdatesDistinctLiveNotesAndEveryMatchingCapturedOccurrence()
    {
        await using var session = new PowerShellSession("shared-properties");
        var history = await ExecuteAsync(session, Fixture);
        var formattedReads = Assert.IsType<int>(session.NativeRunspace.SessionStateProxy.PSVariable.GetValue("reviewGetterReads"));
        var projection = new ResultTableProjectionService().Project(history);
        var review = Assert.IsType<ResultPropertyReview>(await session.OpenResultPropertyReviewAsync(projection.Rows.Take(3).ToArray(), Token));
        Assert.Equal(3, review.OutputCount);
        Assert.Equal(2, review.ObjectCount);
        Assert.DoesNotContain(review.Properties, row => row.Name == "OnlyA");
        Assert.Equal("Relay", Property(review, "Type").DisplayValue);
        Assert.Equal("Ready", Property(review, "State").InitialText);
        Assert.True(Property(review, "State").CanEdit);
        foreach (var name in new[] { "Limit", "Health", "Nested" }) Assert.False(Property(review, name).CanEdit);
        var signal = Property(review, "Signal");
        Assert.True(signal.IsMixed && signal.CanEdit);
        Assert.Equal("Int32", signal.TypeName);
        Assert.Null(signal.InitialText);

        var invalid = await session.ApplyResultPropertyReviewAsync(review, signal, "10 + 15", Token);
        Assert.Contains("Int32", invalid.Error);
        Assert.False(invalid.IsRetired);
        Assert.Equal(new[] { 10, 20, 10, 30 }, history.Select(Signal));

        var applied = await session.ApplyResultPropertyReviewAsync(review, signal, "25", Token);
        Assert.Null(applied.Error);
        Assert.Equal(2, applied.Changes.Count);
        Assert.Equal(new[] { 25, 25, 25, 30 }, history.Select(Signal));
        var patched = ResultTableProjectionService.ReplaceCapturedScalars(projection, applied.Changes);
        Assert.Equal(["25", "25", "25", "30"], patched.Rows.Select(row => row["Signal"]));
        Assert.Equal([25d, 25d, 25d, 30d], patched.Rows.Select(row => row.GetCapturedChartNumber("Signal")));
        Assert.Same(projection.Rows[3], patched.Rows[3]);
        Assert.True((await session.ApplyResultPropertyReviewAsync(review, signal, "40", Token)).IsRetired);
        // The native console formatter may read a script property on emission; this review must not add a read.
        Assert.Equal(formattedReads, session.NativeRunspace.SessionStateProxy.PSVariable.GetValue("reviewGetterReads"));
    }

    [Fact]
    public async Task MutatedOrReplacedTargetRetiresTheWholeReviewWithoutTouchingItsPeer()
    {
        await using var session = new PowerShellSession("shared-properties-stale");
        var history = await ExecuteAsync(session, Fixture);
        var rows = new ResultTableProjectionService().Project(history).Rows.Take(2).ToArray();
        var review = Assert.IsType<ResultPropertyReview>(await session.OpenResultPropertyReviewAsync(rows, Token));
        var property = Property(review, "Signal");
        var second = Assert.IsType<PSObject>(history[1]);
        second.Properties.Remove("Signal");
        second.Properties.Add(new PSNoteProperty("Signal", 20)); // Same value, different write slot.
        var applied = await session.ApplyResultPropertyReviewAsync(review, property, "99", Token);
        Assert.True(applied.IsRetired);
        Assert.Empty(applied.Changes);
        Assert.Equal(new[] { 10, 20, 10, 30 }, history.Select(Signal));

        var current = Assert.IsType<ResultPropertyReview>(await session.OpenResultPropertyReviewAsync(rows, Token));
        var editable = Property(current, "Signal");
        Assert.True((await session.ApplyResultPropertyReviewAsync(current, editable with { }, "99", Token)).IsRetired);
        Assert.True((await session.ApplyResultPropertyReviewAsync(current with { }, editable, "99", Token)).IsRetired);
        second.Properties["Signal"].Value = 21;
        Assert.True((await session.ApplyResultPropertyReviewAsync(current, editable, "99", Token)).IsRetired);
        Assert.Equal(new[] { 10, 21, 10, 30 }, history.Select(Signal));
        var staleCapture = Assert.IsType<ResultPropertyReview>(await session.OpenResultPropertyReviewAsync(rows, Token));
        Assert.False(Property(staleCapture, "Signal").CanEdit);
    }

    [Fact]
    public async Task NewExecutionCancellationAndDiscardDoNotGrantWriteAuthority()
    {
        await using var session = new PowerShellSession("shared-properties-lifetime");
        var history = await ExecuteAsync(session, Fixture);
        var rows = new ResultTableProjectionService().Project(history).Rows.Take(2).ToArray();
        Assert.Null(await session.OpenResultPropertyReviewAsync([rows[0]], Token));
        Assert.Null(await session.OpenResultPropertyReviewAsync(Enumerable.Repeat(rows[0], ResultPropertyReview.MaximumOutputs + 1).ToArray(), Token));
        var review = Assert.IsType<ResultPropertyReview>(await session.OpenResultPropertyReviewAsync(rows, Token));
        await ExecuteAsync(session, "'another command'");
        Assert.True((await session.ApplyResultPropertyReviewAsync(review, Property(review, "Signal"), "99", Token)).IsRetired);
        var reopened = Assert.IsType<ResultPropertyReview>(await session.OpenResultPropertyReviewAsync(rows, Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ApplyResultPropertyReviewAsync(reopened,
            Property(reopened, "Signal"), "99", new CancellationToken(true)));
        session.DiscardResultPropertyReview(reopened);
        Assert.True((await session.ApplyResultPropertyReviewAsync(reopened, Property(reopened, "Signal"), "99", Token)).IsRetired);
        Assert.Equal(new[] { 10, 20, 10, 30 }, history.Select(Signal));
    }

    [Fact]
    public async Task OpeningWaitsForPassiveInspectionAndRespectsCancellation()
    {
        var inspector = new PausingInspection();
        await using var session = new PowerShellSession("shared-properties-queued", inspector);
        var history = await ExecuteAsync(session, Fixture);
        var rows = new ResultTableProjectionService().Project(history).Rows.Take(2).ToArray();
        inspector.Hold = true;
        var preview = session.InspectObjectAsync(history[0]!, previewOnly: false, debuggerStop: null, debuggerFrame: 0, Token);
        using var transient = CancellationTokenSource.CreateLinkedTokenSource(Token);
        try
        {
            await inspector.Entered.Task.WaitAsync(Token);
            var review = session.OpenResultPropertyReviewAsync(rows, Token);
            Assert.False(review.IsCompleted);
            var abandoned = session.OpenResultPropertyReviewAsync(rows, transient.Token);
            transient.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
            inspector.Release.TrySetResult();
            Assert.IsType<ResultPropertyReview>(await review);
        }
        finally
        {
            inspector.Release.TrySetResult();
            await preview;
        }
    }

    private static ResultSharedProperty Property(ResultPropertyReview review, string name) =>
        Assert.Single(review.Properties, row => row.Name == name);

    private static int Signal(object? value) => Assert.IsType<int>(Assert.IsType<PSObject>(value).Properties["Signal"].Value);

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        IReadOnlyList<object?>? values = null;
        await foreach (var e in events.ReadAllAsync(Token))
        {
            Assert.False(e is ErrorReceivedEvent, (e as ErrorReceivedEvent)?.Text);
            if (e is ExecutionCompletedEvent completed) values = completed.Summary.OutputObjects;
        }
        return Assert.IsAssignableFrom<IReadOnlyList<object?>>(values);
    }

    private sealed class PausingInspection : IObjectInspectionService
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Hold { get; set; }
        private readonly ObjectInspectionService _inner = new();

        public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
            bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true)
        {
            if (Hold)
            {
                Entered.TrySetResult();
                Release.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
            }
            return _inner.Inspect(value, maxDepth, maxChildren, previewOnly, cancellationToken, evaluateDeferred);
        }

        public ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot, string propertyName,
            CancellationToken cancellationToken = default) => _inner.ReadDeferredProperty(value, snapshot, propertyName, cancellationToken);
    }
}
