namespace PowerShellAnalyzer.Application.Models;

public interface IObjectInspectionCollectionContinuation
{
    // Call off the UI thread. Every call on this continuation returns the same page.
    ObjectInspectionCollectionPage ReadNext();
}

public sealed record ObjectInspectionCollectionPage(
    IReadOnlyList<ObjectInspectionNode> Items,
    IObjectInspectionCollectionContinuation? Continuation,
    string? Notice = null);
