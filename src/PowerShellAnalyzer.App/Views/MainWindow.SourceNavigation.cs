using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private void OnSourceNavigationKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.OemMinus || e.KeyModifiers is not (KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift)) ||
            DataContext is not MainWindowViewModel owner)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? owner.NavigateSourceForwardCommand : owner.NavigateSourceBackCommand;
        if (command.CanExecute(null))
        {
            e.Handled = true;
            command.Execute(null);
        }
    }

    private void OnSourceNavigationRequested(MainWindowViewModel.SourceNavigationPoint point)
    {
        var owner = _trackedViewModel;
        var revision = point.Document.TextRevision;
        DocumentArea.RevealSourceLocation(point.Document, point.Offset, () => IsVisible && owner is not null &&
            ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedDocument, point.Document) &&
            owner.Documents.Contains(point.Document) && point.Document.TextRevision == revision && point.Document.CaretOffset == point.Offset);
    }
}
