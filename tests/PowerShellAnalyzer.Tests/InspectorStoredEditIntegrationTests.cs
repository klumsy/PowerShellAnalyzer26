using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorStoredEditIntegrationTests
{
    [Fact]
    public async Task ExactStoredNoteCanBeUndoableOnlyOnceEvenWithMatchingNamesAndValues()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("stored-inspector-edit");
        await using var peer = new PowerShellSession("stored-inspector-peer");
        var item = Item();
        var twin = Item();
        var capture = await InspectAsync(session, item, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetCapturedInspectorNoteAsync(twin, capture, "Timeout", 7, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetCapturedInspectorNoteAsync(item, capture, "Timeout", "7", token));
        var edit = Assert.IsType<InspectorStoredEdit>(await session.SetCapturedInspectorNoteAsync(item, capture, "Timeout", 7, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => peer.UndoCapturedInspectorNoteAsync(edit, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.UndoCapturedInspectorNoteAsync(new("Timeout"), token));
        Assert.Equal(7, item.Properties["Timeout"].Value);
        Assert.Equal(5, twin.Properties["Timeout"].Value);
        await session.UndoCapturedInspectorNoteAsync(edit, token);
        Assert.Equal(5, item.Properties["Timeout"].Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.UndoCapturedInspectorNoteAsync(edit, token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DifferentNoteIdentityRetiresSetOrUndoEvenIfTheValueMatches(bool undo)
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("stored-inspector-note-replaced");
        var item = Item();
        var capture = await InspectAsync(session, item, token);
        var edit = undo ? await session.SetCapturedInspectorNoteAsync(item, capture, "Timeout", 7, token) : null;
        item.Properties.Remove("Timeout");
        item.Properties.Add(new PSNoteProperty("Timeout", undo ? 7 : 5));
        if (undo)
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.UndoCapturedInspectorNoteAsync(edit!, token));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetCapturedInspectorNoteAsync(item, capture, "Timeout", 7, token));
        Assert.Equal(undo ? 7 : 5, item.Properties["Timeout"].Value);
    }

    [Fact]
    public async Task UndoRefusesBothNewLiveValuesAndAChainedExecution()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("stored-inspector-retired");
        var item = Item();
        var capture = await InspectAsync(session, item, token);
        var edit = Assert.IsType<InspectorStoredEdit>(await session.SetCapturedInspectorNoteAsync(item, capture, "Timeout", 7, token));
        item.Properties["Timeout"].Value = 9;
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.UndoCapturedInspectorNoteAsync(edit, token));
        Assert.Equal(9, item.Properties["Timeout"].Value);

        capture = await InspectAsync(session, item, token);
        edit = Assert.IsType<InspectorStoredEdit>(await session.SetCapturedInspectorNoteAsync(item, capture, "Timeout", 11, token));
        var events = await session.ExecuteAsync(new("1"), token);
        await foreach (var _ in events.ReadAllAsync(token)) { }
        await InspectAsync(session, item, token);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UndoCapturedInspectorNoteAsync(edit, token));
        Assert.Contains("changed", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(11, item.Properties["Timeout"].Value);
    }

    private static PSObject Item()
    {
        var result = new PSObject();
        result.Properties.Add(new PSNoteProperty("Timeout", 5));
        return result;
    }

    private static async Task<ObjectInspectionSnapshot> InspectAsync(PowerShellSession session, object value, CancellationToken token) =>
        Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(value, false, null, 0, token));
}
