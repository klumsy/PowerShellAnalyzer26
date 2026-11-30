namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugDataTipSnapshot(string SourceText, IReadOnlyList<DebugDataTip> Tips)
{
    public DebugDataTip? FindAtOffset(int offset) =>
        Tips.FirstOrDefault(tip => tip.StartOffset <= offset && offset < tip.EndOffset);
}

public sealed record DebugDataTip(int StartOffset, int EndOffset, string Expression, string TypeName, string? DisplayValue);
