using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceProblemsWindow? _workspaceProblemsWindow;
    private long _workspaceProblemsRevision;

    private async void OnWorkspaceProblemsClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceProblemsAsync();

    private async Task ShowWorkspaceProblemsAsync()
    {
        if (!IsVisible || DataContext is not MainWindowViewModel owner || _isWorkspacePickerOpen)
        {
            return;
        }
        if (_workspaceProblemsWindow is { } active)
        {
            active.Activate();
            return;
        }

        var revision = ++_workspaceProblemsRevision;
        var focusOrigin = FocusManager?.GetFocusedElement();
        using var model = new WorkspaceProblemsViewModel(owner);
        var window = _workspaceProblemsWindow = new WorkspaceProblemsWindow { DataContext = model };
        var result = await window.ShowDialog<WorkspaceProblemsViewModel.WorkspaceProblem?>(this);
        if (!ReferenceEquals(_workspaceProblemsWindow, window))
        {
            return;
        }
        _workspaceProblemsWindow = null;

        if (IsCurrent() && result is { } problem && WorkspaceProblemsViewModel.IsCurrent(owner, problem))
        {
            var origin = owner.CaptureSourceNavigationPoint();
            owner.SelectedDocument = problem.Document;
            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent() && ReferenceEquals(owner.SelectedDocument, problem.Document) &&
                    WorkspaceProblemsViewModel.IsCurrent(owner, problem) && DocumentArea.RevealProblem(problem))
                {
                    owner.RecordSourceJump(origin, problem.Document, problem.Document.CaretOffset);
                }
            }, DispatcherPriority.Loaded);
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent() && (focusOrigin is not Control { IsEffectivelyVisible: true } control ||
                                    GetTopLevel(control) != this || !control.Focus()))
                {
                    DocumentArea.FocusActiveEditor();
                }
            }, DispatcherPriority.Loaded);
        }

        bool IsCurrent() => revision == _workspaceProblemsRevision && IsVisible && ReferenceEquals(DataContext, owner);
    }

    private void CloseWorkspaceProblems()
    {
        _workspaceProblemsRevision++;
        var window = _workspaceProblemsWindow;
        _workspaceProblemsWindow = null;
        window?.Close();
    }
}
