using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class WorkspaceTrashService : IWorkspaceTrashService
{
    public bool IsSupported => OperatingSystem.IsMacOS() || OperatingSystem.IsWindowsVersionAtLeast(6, 2) || OperatingSystem.IsLinux() &&
        RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    public Task<WorkspaceTrashTicket> InspectAsync(string workspace, IReadOnlyList<string> segments, bool directory,
        CancellationToken cancellationToken = default)
    {
        var components = segments.ToArray();
        return Task.Run<WorkspaceTrashTicket>(() =>
            WorkspaceEntryMutation.InspectTrashEntry(workspace, components, directory, cancellationToken), cancellationToken);
    }

    public Task ValidateAsync(WorkspaceTrashTicket ticket, CancellationToken cancellationToken = default) =>
        Task.Run(() => WorkspaceEntryMutation.ValidateTrashEntry(ticket, cancellationToken), cancellationToken);

    public Task MoveAsync(WorkspaceTrashTicket ticket, CancellationToken cancellationToken = default) =>
        OperatingSystem.IsWindows()
            ? RunOnWindowsStaAsync(() => Move(ticket, cancellationToken))
            : Task.Run(() => Move(ticket, cancellationToken), cancellationToken);

    private static void Move(WorkspaceTrashTicket ticket, CancellationToken token)
    {
        try
        {
            WorkspaceEntryMutation.RecycleTrashEntry(ticket, token, NativeWorkspaceTrash.Recycle);
        }
        catch (DllNotFoundException error) when (OperatingSystem.IsLinux())
        {
            throw new IOException("Desktop Trash needs the distribution's GLib/GIO libraries. Install them or use your file manager.", error);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            throw new IOException("The operating system could not recycle this item. No permanent delete was requested.", error);
        }
    }

    [SupportedOSPlatform("windows")]
    private static Task RunOnWindowsStaAsync(Action operation)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                operation();
                completion.SetResult();
            }
            catch (OperationCanceledException error) { completion.SetCanceled(error.CancellationToken); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "Workspace Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
