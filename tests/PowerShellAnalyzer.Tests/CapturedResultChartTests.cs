using System.Management.Automation;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class CapturedResultChartTests
{
    [Fact]
    public void WindowKeepsDraftedMeasuresAndOffersNumbersFirstSeenOnLaterRows()
    {
        var capture = new ResultTableProjectionService().Project(Enumerable.Range(1, 50).Select(index =>
            new Dictionary<string, object?> { ["Rate"] = index <= 32 ? index : null, ["Peak"] = index > 32 ? index : null }));
        var draft = new ResultChartDraft("Selection", 50, ["Rate", "Peak"], start => capture.Rows.Skip(start).Take(32).ToArray(),
            isSelection: true);
        var first = Assert.Single(draft.Measures);
        Assert.Equal("Rate", first.Key);
        Assert.True(first.Included);
        draft.MoveWindow(1);
        Assert.Equal("Rows 33-50 of 50 selected rows", draft.Coverage);
        Assert.Same(first, draft.Measures[0]);
        Assert.True(first.Included);
        Assert.Equal("Rate (no values)", first.DisplayName);
        Assert.False(draft.HasValidMeasures);
        var peak = Assert.Single(draft.Measures, measure => measure.Key == "Peak");
        peak.Included = true;
        var settings = Assert.IsType<ResultChartSettings>(draft.CreateSettings());
        Assert.Equal(32, settings.WindowOffset);
        Assert.Equal(["Rate", "Peak"], settings.Measures);
        draft.StartRow = "0";
        Assert.Null(draft.CreateSettings());
        draft.MoveWindow(-1);
        Assert.Equal("Rows 1-32 of 50 selected rows", draft.Coverage);
        Assert.True(first.Included);
        Assert.True(peak.Included);
        Assert.False(peak.IsAvailable);
        Assert.True(draft.HasValidMeasures);
    }

    [Fact]
    public void UsesOnlyCapturedNumbersAndRetainsEveryCategorySlot()
    {
        var first = new PSObject();
        var known = new PSNoteProperty("Rate", 12.123456m);
        first.Properties.Add(known);
        first.Properties.Add(new PSNoteProperty("Name", "Twin"));
        first.Properties.Add(new PSScriptProperty("Deferred", ScriptBlock.Create("throw 'never read this getter'")));
        var rows = new ResultTableProjectionService().Project([
            first,
            new Dictionary<string, object?> { ["Name"] = "No measure", ["Rate"] = "9", ["Peak"] = double.PositiveInfinity },
            new Dictionary<string, object?> { ["Name"] = "Twin", ["Peak"] = double.Epsilon }
        ]).Rows;
        known.Value = 900;
        var chart = new ChartProjectionService().ProjectCaptured("Capture", [rows[2], rows[0], rows[1]], "Name", ["Peak", "Rate", "Deferred"]);
        Assert.Equal(["Twin", "Twin", "No measure"], chart.CategoryLabels);
        Assert.Equal(["Peak", "Rate"], chart.Series.Select(series => series.Name).ToArray());
        Assert.Equal(1, Assert.Single(chart.Series[0].Points).X);
        Assert.Equal(2, Assert.Single(chart.Series[0].Points).OutputIndex);
        Assert.Equal(double.Epsilon, Assert.Single(chart.Series[0].Points).Y);
        Assert.Equal(2, Assert.Single(chart.Series[1].Points).X);
        Assert.Equal(0, Assert.Single(chart.Series[1].Points).OutputIndex);
        Assert.Equal(12.123456, Assert.Single(chart.Series[1].Points).Y);
        Assert.Contains(ChartKind.StackedBar, chart.SupportedKinds);
    }

    [Fact]
    public void OffersOnlyDisplayedNumericColumnsAndNamesTheRowLimit()
    {
        var capture = new ResultTableProjectionService().Project(Enumerable.Range(0, 40).Select(index =>
            new Dictionary<string, object?> { ["Name"] = "Row", ["Rate"] = index, ["Hidden"] = index, ["Text"] = "9" }));
        var draft = new ResultChartDraft("Group", 40, ["Name", "Rate", "Text"], start => capture.Rows.Skip(start).Take(32).ToArray());
        Assert.Equal("Rows 1-32 of 40 matching rows", draft.Coverage);
        Assert.Equal("Rate", Assert.Single(draft.Measures).Key);
        Assert.Equal("Name", draft.Label!.Key);
        Assert.Equal(["Rate"], draft.CreateSettings()!.Measures);
        draft.Measures[0].Included = false;
        Assert.Null(draft.CreateSettings());

        var projection = new ChartProjectionService().ProjectCaptured("Group", capture.Rows, null, ["Rate"]);
        Assert.Equal(32, Assert.Single(projection.Series).Points.Count);
        Assert.Equal("Output 32", projection.CategoryLabels[^1]);
    }
}
