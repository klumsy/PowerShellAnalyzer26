using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IObjectInspectionService
{
    ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
        bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true);

    ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot, string propertyName,
        CancellationToken cancellationToken = default);
}
