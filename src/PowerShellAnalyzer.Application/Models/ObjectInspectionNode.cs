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
    public bool CanEditNestedNote { get; init; }
}
