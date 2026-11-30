namespace PowerShellAnalyzer.Application.Models;

public enum LocalRunspaceOwnership
{
    Unmanaged,
    WorkbenchTab,
    ClosingTab
}

public sealed record LocalRunspaceInfo(Guid InstanceId, int NativeId, string Name, string State,
    string Availability, LocalRunspaceOwnership Ownership, string? OwnerName);
