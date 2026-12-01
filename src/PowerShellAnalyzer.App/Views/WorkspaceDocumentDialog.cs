using Avalonia.Controls;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public interface IWorkspaceDocumentDialog
{
    Task<UnsavedDocumentChoice> ConfirmCloseAsync(Window owner, string title, string? path);
    Task<UnsavedDocumentChoice> ConfirmWindowCloseAsync(Window owner, string title, string? path, bool canKeepDraft) =>
        ConfirmCloseAsync(owner, title, path);
    Task<bool> ConfirmRevertAsync(Window owner, string title, string path);
}

internal sealed class WorkspaceDocumentDialog : IWorkspaceDocumentDialog
{
    public Task<UnsavedDocumentChoice> ConfirmCloseAsync(Window owner, string title, string? path) =>
        new DocumentConfirmationWindow(title, path, isRevert: false).ShowDialog<UnsavedDocumentChoice>(owner);

    public Task<UnsavedDocumentChoice> ConfirmWindowCloseAsync(Window owner, string title, string? path, bool canKeepDraft) =>
        new DocumentConfirmationWindow(title, path, isRevert: false, canKeepDraft).ShowDialog<UnsavedDocumentChoice>(owner);

    public async Task<bool> ConfirmRevertAsync(Window owner, string title, string path) =>
        await new DocumentConfirmationWindow(title, path, isRevert: true).ShowDialog<UnsavedDocumentChoice>(owner)
            == UnsavedDocumentChoice.Discard;
}
