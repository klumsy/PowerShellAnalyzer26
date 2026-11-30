using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultTableMultiSortTests
{
    [Fact]
    public void UsesEveryTypedCriterionAndOnlyThenUsesTheOccurrenceIndex()
    {
        var late = new DateTime(2025, 1, 10);
        var early = new DateTime(2025, 1, 2);
        var first = Entry("A", 10, early);
        first.Properties.Add(new PSScriptProperty("Deferred", ScriptBlock.Create("throw 'must not evaluate'")));
        var projection = new ResultTableProjectionService().Project(
        [
            first, Entry("B", 2, late), Entry("A", 2, early), Entry("A", 10, late),
            Entry("B", 10, late), Entry("A", 10, late), Entry("A", null, late), Entry("A", 10, null)
        ]);

        Assert.Equal([2, 3, 5, 0, 7, 6, 1, 4], Sort([new("Team"), new("Score"), new("When", true)]));
        Assert.Equal([4, 1, 0, 3, 5, 7, 2, 6], Sort([new("Team", true), new("Score", true), new("When")]));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], Sort([]));

        int[] Sort(ResultSortCriterion[] keys) =>
            ResultTableSorting.Sort(projection.Rows, keys).Select(row => row.OutputIndex).ToArray();

        static PSObject Entry(string team, int? score, DateTime? date)
        {
            var value = new PSObject();
            value.Properties.Add(new PSNoteProperty("Team", team));
            value.Properties.Add(new PSNoteProperty("Score", score));
            value.Properties.Add(new PSNoteProperty("When", date));
            return value;
        }
    }

    [Fact]
    public void SortingCapturedRowsDoesNotReadGettersAgain()
    {
        var higher = new CountedResult(10);
        var lower = new CountedResult(2);
        var projection = new ResultTableProjectionService().Project([higher, lower]);

        var order = ResultTableSorting.Sort(projection.Rows, [new("Team"), new("Score")]);
        Assert.Equal([1, 0], order.Select(row => row.OutputIndex).ToArray());
        Assert.Equal(2, higher.ReadCount());
        Assert.Equal(2, lower.ReadCount());
    }

    private sealed class CountedResult(int score)
    {
        private int _reads;
        public int ReadCount() => _reads;
        public string Team { get { _reads++; return "A"; } }
        public int Score { get { _reads++; return score; } }
    }
}
