namespace PowerShellAnalyzer.Application.Models;

public sealed record InspectorNestedNoteDraft(string Path, string TypeName, string Text, object Original)
{
    public bool IsPausedLocal { get; init; }
}

public sealed record InspectorNestedNoteEditResult(ObjectInspectionSnapshot? Snapshot, string? Error = null)
{
    public object? Owner { get; init; }
    public ObjectInspectionSnapshot? PreviousOwnerSnapshot { get; init; }
    public ObjectInspectionEntry? Confirmed { get; init; }
    public string? OwnerCaption { get; init; }
    public DebugStopInfo? RefreshedStop { get; init; }
}
