using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchCopyStateTests
{
    [Theory]
    [InlineData("single", "single")]
    [InlineData(" first \r\nsecond", " first\u2026")]
    [InlineData("first\rsecond", "first\u2026")]
    [InlineData("\nsecond", "\u2026")]
    public void RowPreviewDoesNotChangeCapturedText(string text, string preview)
    {
        var watch = new DebuggerWatchEntryViewModel(text)
        {
            DisplayValue = text,
            EvaluationState = DebuggerWatchEvaluationState.Ready,
            EvaluationSource = DebuggerWatchEvaluationSource.DebuggerFrame
        };
        Assert.Equal(preview, watch.ExpressionPreview);
        Assert.Equal(preview, watch.ValuePreview);
        Assert.Equal((text, null), watch.GetCapturedCopyText());
    }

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
