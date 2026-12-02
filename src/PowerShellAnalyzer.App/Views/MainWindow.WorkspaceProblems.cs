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
        window.Closed += (_, _) => model.Dispose();
        var result = await window.ShowDialog<WorkspaceProblemsViewModel.ProblemNavigation?>(this);
        if (!ReferenceEquals(_workspaceProblemsWindow, window))
        {
            return;
        }
        _workspaceProblemsWindow = null;

        if (IsCurrent() && result is { } problem && problem.IsCurrent(owner))
        {
            owner.SelectedDocument = problem.Document;
            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent() && ReferenceEquals(owner.SelectedDocument, problem.Document) &&
                    problem.IsCurrent(owner) && DocumentArea.RevealProblem(problem))
                {
                    owner.RecordSourceJump(problem.Origin, problem.Document, problem.Document.CaretOffset);
                    if (problem.Correction is not null)
                        owner.StatusText = "Applied the suggested fix to the draft. It was not saved or run.";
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
