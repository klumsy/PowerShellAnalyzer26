using System.Collections.Specialized;
using System.Management.Automation;
using System.Security;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.PowerShell;
using static PowerShellAnalyzer.App.ViewModels.DebuggerStopComparison;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerStopComparisonTests
{
    [Fact]
    public void ComparesNamesCaseInsensitivelyAndReportsValuesTypesAndPresence()
    {
        var archive = new DebuggerStopArchive();
        Record(archive, 1,
            [Local("Rate", "41"), Local("same", "stable"), Local("slot", "5"), Local("retired", "yes")]);
        Record(archive, 2,
            [Local("rate", "42"), Local("same", "stable"), Local("slot", "5", "String"), Local("new", "")]);
        var (selected, baseline) = Pair(archive);
        var rows = Compare(baseline, selected);
        Assert.Equal(new[] { "rate", "slot", "new", "retired", "same" }, rows.Select(row => row.Name));
        Assert.Equal(new[] { Difference.Value, Difference.Value, Difference.OnlySelected, Difference.OnlyBaseline, Difference.Same },
            rows.Select(row => row.Result));
        Assert.Equal(("41", "42"), (rows[0].BaselineValue, rows[0].SelectedValue));
        Assert.Contains("String", rows[1].SelectedDetails);
        Assert.Equal("(empty string)", rows[2].SelectedValue);
        Assert.Equal("No capture", rows[3].SelectedValue);
    }

    [Fact]
    public void PartialSnapshotsDoNotInferAbsenceOrEqualityFromUnrecordedValues()
    {
        var archive = new DebuggerStopArchive();
        var longText = new string('a', 520);
        var longName = new string('n', 514);
        Record(archive, 1, [Local("clipped", longText), Local("secret", "<secure value>", complete: false),
            Local("ambiguous", "1"), Local("AMBIGUOUS", "2"), Local(longName, "3"), Local("known", "1")], count: 110);
        Record(archive, 2, [Local("clipped", longText + "differs"), Local("secret", "<secure value>", complete: false),
            Local("ambiguous", "3"), Local(longName, "4"), Local("selected", "5"), Local("known", "2")]);
        var (selected, baseline) = Pair(archive);
        var rows = Compare(baseline, selected);
        Assert.Equal(Difference.Value, Assert.Single(rows, row => row.Name == "known").Result);
        Assert.All(rows.Where(row => row.Name != "known"), row => Assert.Equal(Difference.Unavailable, row.Result));
        Assert.DoesNotContain(rows, row => row.BaselineValue.Length > 512 || row.SelectedValue.Length > 512);
        Assert.Equal("No capture", Assert.Single(rows, row => row.Name == "ambiguous").BaselineValue);
    }

    [Fact]
    public void BaselineDoesNotCompareMetadataOnlyStopsAndCanIncludeIdenticalCaptures()
    {
        var archive = new DebuggerStopArchive();
        Record(archive, 1, [Local("value", "1")]);
        Record(archive, 2, [Local("value", "1")]);
        Record(archive, 3, [], verified: false);
        var vm = new DebuggerStopHistoryViewModel(archive.Capture(), "Test");
        Assert.False(vm.CanSetBaseline);
        vm.SelectedStop = vm.Stops[2];
        vm.SetBaseline();
        Assert.True(vm.HasBaseline);
        Assert.False(vm.IsComparing);
        vm.SelectedStop = vm.Stops[0];
        Assert.False(vm.IsComparing);
        Assert.Empty(vm.ComparisonRows);
        vm.SelectedStop = vm.Stops[1];
        Assert.True(vm.IsComparing);
        Assert.False(vm.HasComparisonRows);
        vm.ShowUnchanged = true;
        Assert.Equal(Difference.Same, Assert.Single(vm.ComparisonRows).Result);
        vm.ClearBaseline();
        Assert.False(vm.IsComparing);
        Assert.Empty(vm.ComparisonRows);
    }

    [Fact]
    public void ComparesStoredPathsByPropertyNameExactStringKeyAndArrayPosition()
    {
        var before = new OrderedDictionary(StringComparer.Ordinal) { ["Relay"] = new[] { "one", "same" }, ["relay"] = 42, ["old"] = true };
        var after = new OrderedDictionary(StringComparer.Ordinal) { ["relay"] = "42", ["Relay"] = new[] { "two", "same" }, ["new"] = false };
        var row = CompareStructured(Bag("Status", before), Bag("status", after));
        Assert.Equal(Difference.MemberValues, row.Result);
        var members = Assert.IsAssignableFrom<IReadOnlyList<ComparedLocal>>(row.Members);
        Assert.Equal(("one", "two", Difference.Value), Values(".status[\"Relay\"][0]"));
        Assert.Equal(("same", "same", Difference.Same), Values(".status[\"Relay\"][1]"));
        Assert.Equal(("42", "42", Difference.Value), Values(".status[\"relay\"]"));
        Assert.Equal(Difference.OnlyBaseline, Values(".status[\"old\"]").Item3);
        Assert.Equal(Difference.OnlySelected, Values(".status[\"new\"]").Item3);

        (string, string, Difference) Values(string path)
        {
            var child = Assert.Single(members, item => item.Name == path);
            return (child.BaselineValue, child.SelectedValue, child.Result);
        }
    }

    [Fact]
    public void IncompleteBranchesUnconvertedKeysRedactionAndClippedTextDoNotImplyEqualityOrPresence()
    {
        using var secret = new SecureString();
        secret.AppendChar('s');
        var oldMap = new OrderedDictionary { ["note"] = "one\ttwo", ["Long"] = new string('a', 420), ["Secret"] = secret,
            [(object)42] = 1, ["Wide"] = Enumerable.Range(0, 20).ToArray() };
        var newMap = new OrderedDictionary { ["note"] = "one two", ["Long"] = new string('a', 419) + "b", ["Secret"] = secret,
            ["added"] = 1, ["Wide"] = new[] { 0, -1 } };
        var row = CompareStructured(oldMap, newMap);
        var members = Assert.IsAssignableFrom<IReadOnlyList<ComparedLocal>>(row.Members);
        Assert.Equal(Difference.MemberValues, row.Result);
        Assert.Equal(("one\\ttwo", "one two", Difference.Value), Values("[\"note\"]"));
        Assert.Equal(Difference.Value, Values("[\"Wide\"][1]").Item3);
        Assert.Equal(Difference.OnlyBaseline, Values("[\"Wide\"][2]").Item3);
        Assert.Equal(Difference.Unavailable, Values("[\"Wide\"] (uncaptured members)").Item3);
        Assert.Equal(Difference.Unavailable, Values("[\"Long\"]").Item3);
        Assert.Equal(("<secure value>", "<secure value>", Difference.Unavailable), Values("[\"Secret\"]"));
        Assert.Equal(Difference.Unavailable, Values("[\"added\"]").Item3);
        Assert.Equal(Difference.Unavailable, Values("(uncaptured members)").Item3);

        (string, string, Difference) Values(string path)
        {
            var child = Assert.Single(members, item => item.Name == path);
            return (child.BaselineValue, child.SelectedValue, child.Result);
        }
    }

    private static ComparedLocal CompareStructured(object before, object after)
    {
        var archive = new DebuggerStopArchive();
        Record(archive, 1, [Capture(before)]);
        Record(archive, 2, [Capture(after)]);
        var (selected, baseline) = Pair(archive);
        return Assert.Single(Compare(baseline, selected));

        static DebuggerStopArchive.RecordedLocal Capture(object value)
        {
            var structure = Assert.IsType<PowerShellAnalyzer.Application.Models.DebugCapturedLocalStructure>(new DebuggerLocalStructureCapture().Capture(value));
            return Local("inventory", structure.Summary, value.GetType().Name, complete: false) with { Structure = structure };
        }
    }

    private static PSObject Bag(string name, object value)
    {
        var bag = new PSObject();
        bag.Properties.Add(new PSNoteProperty(name, value));
        return bag;
    }

    private static void Record(DebuggerStopArchive archive, int id, DebuggerStopArchive.RecordedLocal[] locals,
        int? count = null, bool verified = true)
    {
        var frame = DebuggerStopArchive.ProjectFrame(0, true, "test", "test.ps1:1", null, locals, count ?? locals.Length, verified);
        Assert.True(archive.Record(new(id, frame, [frame], 0), "Step", DateTimeOffset.UtcNow, runId: 1));
    }

    private static (DebuggerStopArchive.RecordedFrame Selected, DebuggerStopArchive.RecordedFrame Baseline) Pair(DebuggerStopArchive archive)
    {
        var stops = archive.Capture();
        return (stops[0].ExecutionFrame, stops[1].ExecutionFrame);
    }

    private static DebuggerStopArchive.RecordedLocal Local(string name, string value, string type = "Int32", bool complete = true) =>
        new(name, type, value, null, null) { HasComparableValue = complete };
}
