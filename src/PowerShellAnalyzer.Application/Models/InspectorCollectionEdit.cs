namespace PowerShellAnalyzer.Application.Models;

// Only the issuing session recognizes this exact draft instance.
public sealed record InspectorCollectionEditDraft(
    string PropertyName, string ElementTypeName, bool AllowsNull, IReadOnlyList<string?> Items)
{
    public IReadOnlyList<string>? Keys { get; init; }
    public IReadOnlyList<InspectorCollectionValueType>? ItemTypes { get; init; }
}

public sealed record InspectorCollectionValueType(string Name, bool AllowsNull);

public sealed record InspectorCollectionEditResult(ObjectInspectionSnapshot? Snapshot, string? Error)
{
    public IReadOnlyList<object?>? ConfirmedItems { get; init; }
    public IReadOnlyList<string>? ConfirmedKeys { get; init; }
}
