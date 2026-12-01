namespace PowerShellAnalyzer.Application.Models;

public enum LocalRunspaceOwnership
{
    Unmanaged,
    WorkbenchTab,
    ClosingTab,
    OtherAnalyzerSession
}

public sealed record LocalRunspaceInfo(Guid InstanceId, int NativeId, string Name, string State,
    string Availability, LocalRunspaceOwnership Ownership, string? OwnerName)
{
    public bool CanAttach { get; init; }
    public LocalPowerShellProcess? HostProcess { get; init; }
}

public sealed record LocalRunspaceAttachTarget(Guid InstanceId, int NativeId)
{
    public LocalPowerShellProcess? HostProcess { get; init; }
}

public sealed record LocalPowerShellProcess(int ProcessId, string Name, string AppDomain, long StartTimeUtcTicks);
