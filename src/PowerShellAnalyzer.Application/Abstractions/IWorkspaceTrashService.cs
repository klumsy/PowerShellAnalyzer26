namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceTrashService
{
    bool IsSupported { get; }
    Task<WorkspaceTrashTicket> InspectAsync(string workspace, IReadOnlyList<string> segments, bool directory,
        CancellationToken cancellationToken = default);
    Task ValidateAsync(WorkspaceTrashTicket ticket, CancellationToken cancellationToken = default);
    Task MoveAsync(WorkspaceTrashTicket ticket, CancellationToken cancellationToken = default);
}

public abstract record WorkspaceTrashTicket;
