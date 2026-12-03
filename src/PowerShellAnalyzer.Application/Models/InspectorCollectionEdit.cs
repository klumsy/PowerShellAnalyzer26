namespace PowerShellAnalyzer.Application.Models;

// Only the issuing session recognizes this exact draft instance.
public sealed record InspectorCollectionEditDraft(
    string PropertyName, string ElementTypeName, bool AllowsNull, IReadOnlyList<string?> Items)
{
    public string? ContainerTypeName { get; init; }
    public IReadOnlyList<string>? Keys { get; init; }
    public IReadOnlyList<InspectorCollectionValueType>? ItemTypes { get; init; }
    public IReadOnlyDictionary<int, ResultSnapshotNode>? RetainedItems { get; init; }
    public IReadOnlyList<InspectorCollectionValueType> NewItemTypes { get; init; } = [];
    public int MaximumItems { get; init; }
}

public sealed record InspectorCollectionValueType(string Name, bool AllowsNull);
public sealed record InspectorDictionaryEntryEdit(string Key, string? Value, int? SourceIndex, string? NewValueType = null,
    bool KeepOriginal = false);
public sealed record InspectorArrayEntryEdit(string? Value, int? SourceIndex, string? NewValueType = null, bool KeepOriginal = false);

public sealed record InspectorCollectionEditSubmission(IReadOnlyList<string?> Values,
    IReadOnlyList<InspectorDictionaryEntryEdit>? DictionaryEntries = null,
    IReadOnlyList<InspectorArrayEntryEdit>? MixedArrayEntries = null);

public sealed record InspectorCollectionEditResult(ObjectInspectionSnapshot? Snapshot, string? Error)
{
    public IReadOnlyList<object?>? ConfirmedItems { get; init; }
    public IReadOnlyList<string>? ConfirmedKeys { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public InspectorCollectionReplacement? Replacement { get; init; }
}

public sealed record InspectorCollectionReplacement(object Owner, string Member, object Previous, object Value);
