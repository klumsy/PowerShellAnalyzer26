using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorSheetShareTests
{
    [Fact]
    public void CapturesOnlyPropertyRowsAndNeverReadsAnUnloadedPage()
    {
        var continuation = new UnreadPage();
        var report = Assert.IsType<InspectorSheetShare>(InspectorSheetShare.Capture("Relay", [
            new InspectorCategoryHeader("Pinned", true, true, 1),
            new PropertyEntryViewModel("Port", "1941", "Int32"),
            new InspectorInlineRowViewModel(new PropertyNodeViewModel("Ready", "Boolean", "True", "$.Relay.Ready",
                [], "", false, null), "$.Relay", 1, false),
            new InspectorInlineRowViewModel(PropertyNodeViewModel.CollectionPage(continuation), "$.Relay", 1, false)
        ], out var error));
        Assert.Empty(error);
        Assert.Equal(["$.Port", "$.Relay.Ready"], report.Rows.Select(row => row.Path));
        Assert.Equal(["1941", "True"], report.Rows.Select(row => row.Value));
        Assert.All(report.ToTableRows(), row => Assert.Null(row.Source));
    }

    [Fact]
    public void AnOversizedSheetDoesNotProduceAPartialExport()
    {
        var rows = Enumerable.Repeat<object>(new PropertyEntryViewModel("Reading", "41", "Int32"), InspectorSheetShare.RowLimit + 1).ToArray();
        Assert.Null(InspectorSheetShare.Capture("Relay", rows, out var error));
        Assert.Contains("Filter Properties", error, StringComparison.Ordinal);
        Assert.Null(InspectorSheetShare.Capture("Relay", [new PropertyEntryViewModel("Notes", new string('a', 2_000_001))], out error));
        Assert.Contains("Filter Properties", error, StringComparison.Ordinal);
    }

    private sealed class UnreadPage : IObjectInspectionCollectionContinuation
    {
        public ObjectInspectionCollectionPage ReadNext() => throw new InvalidOperationException("The export must not read the next page.");
    }
}
