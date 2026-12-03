namespace PowerShellAnalyzer.Application.Models;

public sealed record ResultPropertyReview(int OutputCount, int ObjectCount, IReadOnlyList<ResultSharedProperty> Properties)
{
    public const int MaximumOutputs = 32;
}

public sealed record ResultSharedProperty(string Name, string DisplayValue, string TypeName, bool IsMixed,
    bool CanEdit = false, string? InitialText = null)
{
    public string Availability => CanEdit ? IsMixed ? "Mixed" : "Editable" : "Read-only";
}

public sealed record ResultSharedPropertyChange(object Owner, object Previous, ObjectInspectionSnapshot Before,
    ObjectInspectionEntry Confirmed, string Caption);

public sealed record ResultPropertyApplyResult(IReadOnlyList<ResultSharedPropertyChange> Changes, string? Error = null, bool IsRetired = false);
