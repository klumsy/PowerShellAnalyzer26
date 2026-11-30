using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchCopyStateTests
{
    [Theory]
    [InlineData(DebuggerWatchEvaluationState.Ready, "", "")]
    [InlineData(DebuggerWatchEvaluationState.Ready, "<null>", "<null>")]
    [InlineData(DebuggerWatchEvaluationState.Empty, "<no result>", null)]
    public void RestoringAValueOrEmptyCaptureDoesNotTurnItIntoTheLatestError(
        DebuggerWatchEvaluationState state, string preview, string? copyValue)
    {
        var watch = new DebuggerWatchEntryViewModel("$reading")
        {
            IsPinned = true,
            EvaluationState = state,
            EvaluationSource = DebuggerWatchEvaluationSource.DebuggerFrame,
            DisplayValue = preview
        };
        watch.RememberCapture();
        Assert.Equal((copyValue, null), watch.GetCapturedCopyText());

        watch.EvaluationState = DebuggerWatchEvaluationState.Error;
        watch.DisplayValue = "refresh failed";
        Assert.Equal((null, "refresh failed"), watch.GetCapturedCopyText());
        Assert.True(watch.RestorePinnedCapture());
        Assert.True(watch.IsStale);
        Assert.Equal((copyValue, null), watch.GetCapturedCopyText());

        watch.IsStale = false;
        watch.DisplayValue = "new failure";
        Assert.Equal((null, "new failure"), watch.GetCapturedCopyText());
    }
}
