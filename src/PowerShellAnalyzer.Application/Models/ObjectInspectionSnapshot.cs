namespace PowerShellAnalyzer.Application.Models;

public sealed record ObjectInspectionSnapshot(
    string DetailsText,
    IReadOnlyList<ObjectInspectionEntry> SummaryEntries,
    IReadOnlyList<ObjectInspectionNode> Tree,
    string TypeName,
    string RawText,
    bool IsPreview,
    bool HasDeferredReads = false)
{
    public string? PassiveObjectIdentity { get; internal init; }
    internal bool HasDeferredTreeReads { get; init; }
}
