namespace PowerShellAnalyzer.Application.Models;

// Only the issuing session recognizes this exact draft instance.
public sealed record InspectorCollectionEditDraft(
    string PropertyName, string ElementTypeName, bool AllowsNull, IReadOnlyList<string?> Items);

public sealed record InspectorCollectionEditResult(ObjectInspectionSnapshot? Snapshot, string? Error)
{
    public IReadOnlyList<object?>? ConfirmedItems { get; init; }
}
