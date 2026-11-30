using System.Collections.Specialized;
using System.Management.Automation;
using System.Security;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class SensitiveHierarchyAndChartTests
{
    private const string SyntheticText = "74539";

    [Fact]
    public void HierarchyMasksSensitiveLeavesAndKeysWithoutReplacingRawValues()
    {
        using var secret = new SecureString();
        var credential = new PSCredential("synthetic-account", secret);
        var (wrappedCredential, credentialProbe) = WrapWithStringProbe(credential);
        var (wrappedSecret, secretProbe) = WrapWithStringProbe(secret);

        AssertLeaf(ResultHierarchyProjection.Project(0, credential), "<credential>", credential);
        AssertLeaf(ResultHierarchyProjection.Project(1, secret), "<secure value>", secret);
        AssertLeaf(ResultHierarchyProjection.Project(2, wrappedCredential), "<credential>", wrappedCredential);

        var bag = new PSObject();
        bag.Properties.Add(new PSNoteProperty("Secret", wrappedSecret));
        bag.Properties.Add(new PSNoteProperty("Name", "ordinary"));
        var map = new OrderedDictionary { [wrappedCredential] = wrappedSecret, ["bag"] = bag };
        var root = ResultHierarchyProjection.Project(3, PSObject.AsPSObject(map));

        var entries = ReadBranch(root);
        Assert.Collection(entries,
            entry =>
            {
                Assert.Equal("<credential>", entry.Name);
                Assert.Equal(ResultHierarchyRowShape.Dictionary, entry.Shape);
                AssertLeaf(entry, "<secure value>", wrappedSecret);
            },
            entry =>
            {
                Assert.Equal("bag", entry.Name);
                Assert.Equal("ordinary", entry.Contents);
                Assert.Same(bag, entry.RawValue);
                var property = Assert.Single(ReadBranch(entry), child => child.Name == "Secret");
                Assert.Equal(ResultHierarchyRowShape.Properties, property.Shape);
                AssertLeaf(property, "<secure value>", wrappedSecret);
            });
        Assert.Equal(0, credentialProbe.Calls);
        Assert.Equal(0, secretProbe.Calls);
    }

    [Fact]
    public void ChartsDoNotCoerceSensitiveScalarsOrReflectTheirMembers()
    {
        using var secret = new SecureString();
        var credential = new PSCredential("synthetic-account", secret);
        var (wrappedCredential, credentialProbe) = WrapWithStringProbe(credential);
        var (wrappedSecret, secretProbe) = WrapWithStringProbe(secret);

        var projection = new ChartProjectionService().Project([credential, secret, wrappedCredential, wrappedSecret, PSObject.AsPSObject(7)]);

        var series = Assert.Single(projection.Series);
        Assert.Equal("Value", series.Name);
        var point = Assert.Single(series.Points);
        Assert.Equal(("5", 5d, 7d), (point.Label, point.X, point.Y));
        Assert.Equal(0, credentialProbe.Calls);
        Assert.Equal(0, secretProbe.Calls);
    }

    [Fact]
    public void ChartRowsMaskSensitiveLabelsAndKeysButKeepOrdinaryNumbers()
    {
        using var secret = new SecureString();
        var credential = new PSCredential("synthetic-account", secret);
        var (wrappedCredential, credentialProbe) = WrapWithStringProbe(credential);
        var (wrappedSecret, secretProbe) = WrapWithStringProbe(secret);
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty("Name", wrappedCredential));
        row.Properties.Add(new PSNoteProperty("NotNumeric", wrappedSecret));
        row.Properties.Add(new PSNoteProperty("Count", 7));
        var map = new OrderedDictionary { ["Label"] = wrappedSecret, [wrappedCredential] = 11 };

        var projection = new ChartProjectionService().Project([row, PSObject.AsPSObject(map)]);

        Assert.False(projection.UsesScatterCoordinates);
        Assert.Collection(projection.Series,
            series =>
            {
                Assert.Equal("Count", series.Name);
                var point = Assert.Single(series.Points);
                Assert.Equal(("<credential>", 7d), (point.Label, point.Y));
            },
            series =>
            {
                Assert.Equal("<credential>", series.Name);
                var point = Assert.Single(series.Points);
                Assert.Equal(("<secure value>", 11d), (point.Label, point.Y));
            });
        Assert.Equal(0, credentialProbe.Calls);
        Assert.Equal(0, secretProbe.Calls);
    }

    private static void AssertLeaf(HierarchicalResultNodeViewModel node, string marker, object value)
    {
        Assert.Equal(marker, node.Contents);
        Assert.Same(value, node.RawValue);
        Assert.False(node.HasChildren);
        Assert.Null(node.TakeLoader());
    }

    private static IReadOnlyList<HierarchicalResultNodeViewModel> ReadBranch(HierarchicalResultNodeViewModel node) =>
        node.TakeLoader()!(TestContext.Current.CancellationToken);

    private static (PSObject Wrapper, StringProbe Probe) WrapWithStringProbe(object value)
    {
        var wrapper = new PSObject(value);
        var probe = new StringProbe();
        wrapper.Properties.Add(new PSNoteProperty("StringProbe", probe));
        wrapper.Members.Add(new PSCodeMethod("ToString", typeof(SensitiveHierarchyAndChartTests).GetMethod(nameof(ProbeToString))!));
        Assert.Equal(SyntheticText, wrapper.ToString());
        Assert.Equal(1, probe.Calls);
        probe.Calls = 0;
        return (wrapper, probe);
    }

    public static string ProbeToString(PSObject wrapper)
    {
        ((StringProbe)wrapper.Properties["StringProbe"].Value).Calls++;
        return SyntheticText;
    }

    private sealed class StringProbe
    {
        public int Calls { get; set; }
    }
}
