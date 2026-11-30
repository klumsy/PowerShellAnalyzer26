using System.Management.Automation;
using System.Security;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class SensitiveOutputDisplayTests
{
    [Fact]
    public void GroupedResultsUseMarkersWithoutChangingTheSourceOrRedactingOrdinaryStrings()
    {
        using var secret = new SecureString();
        secret.AppendChar('x');
        var wrapped = PSObject.AsPSObject(secret);
        var credential = PSObject.AsPSObject(new PSCredential("demo-user", secret));
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty("Input", wrapped));
        row.Properties.Add(new PSNoteProperty("Label", "unchanged"));

        var projection = new ResultTableProjectionService().Project([credential, row, "explicit plain text"]);
        Assert.Same(credential, projection.Rows[0].Source);
        Assert.Equal("<credential>", projection.Rows[0]["Value"]);
        Assert.Same(row, projection.Rows[1].Source);
        Assert.Equal("<secure value>", projection.Rows[1][ResultTableColumn.PropertyKey("Input")]);
        Assert.Equal("unchanged", projection.Rows[1][ResultTableColumn.PropertyKey("Label")]);
        Assert.Equal("explicit plain text", projection.Rows[2]["Value"]);
    }

    [Fact]
    public void InspectorAndPickerDisplayMarkersWhileRetainingTheOriginalValue()
    {
        using var secret = new SecureString();
        var wrapped = PSObject.AsPSObject(secret);
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty("Name", wrapped));

        var snapshot = new ObjectInspectionService().Inspect(row, previewOnly: true);
        var entry = Assert.Single(snapshot.SummaryEntries);
        Assert.Equal("<secure value>", entry.Value);
        Assert.Same(wrapped, entry.RawValue);
        Assert.Equal("<secure value>", new ObjectDisplayTextService().DescribePassiveIdentity(row));
    }
}
