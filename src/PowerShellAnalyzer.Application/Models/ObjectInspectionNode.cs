namespace PowerShellAnalyzer.Application.Models;

public sealed record ObjectInspectionNode(
    string Name,
    string TypeName,
    string DisplayValue,
    IReadOnlyList<ObjectInspectionNode> Children,
    string? CapturedPath)
{
    public bool HasCapturedCollectionItems { get; init; }
    public IObjectInspectionCollectionContinuation? CollectionContinuation { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CapturedInspectionValue? CapturedValue { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CapturedInspectionValue? CollectionDrillValue { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanEditNestedNote { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanEditNestedCollection { get; init; }
    internal InspectionComparisonKind ComparisonKind { get; init; }
    internal string? ComparisonType { get; init; }
    internal bool ComparisonChildrenComplete { get; init; }

    public ObjectInspectionNode AppendCapturedCollectionPage(ObjectInspectionCollectionPage page)
    {
        var items = page.Notice is { Length: > 0 } notice
            ? page.Items.Append(new ObjectInspectionNode("(collection)", string.Empty, notice, [], null))
            : page.Items;
        var combined = Children.Concat(items).ToArray();
        return this with
        {
            Children = Array.AsReadOnly(combined),
            CollectionContinuation = page.Continuation,
            ComparisonChildrenComplete = page.Continuation is null && page.Notice is null &&
                combined.All(static child => child.CapturedPath is not null)
        };
    }
}

internal enum InspectionComparisonKind { Opaque, Unavailable, Scalar, PropertyBag, Array, Dictionary }
