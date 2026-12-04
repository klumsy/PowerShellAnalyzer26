using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    public static KeyGesture LastEditGesture { get; } = new(Key.Back, KeyModifiers.Shift |
        (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));

    private void OnSourceNavigationKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel owner) return;
        var command = (e.Key, e.KeyModifiers) switch
        {
            (Key.OemMinus, KeyModifiers.Control) => owner.NavigateSourceBackCommand,
            (Key.OemMinus, KeyModifiers.Control | KeyModifiers.Shift) => owner.NavigateSourceForwardCommand,
            (Key.Back, KeyModifiers.Control | KeyModifiers.Shift or KeyModifiers.Meta | KeyModifiers.Shift) => owner.NavigateToLastEditCommand,
            _ => null
        };
        if (command?.CanExecute(null) == true)
        {
            e.Handled = true;
            command.Execute(null);
        }
    }

    private void OnSourceNavigationRequested(MainWindowViewModel.SourceNavigationPoint point)
    {
        var owner = _trackedViewModel;
        var revision = point.Document.TextRevision;
        var currentCaret = point.SecondaryPane.HasValue ? point.Document.CaretOffset : point.Offset;
        DocumentArea.RevealSourceLocation(point.Document, point.Offset, () => IsVisible && owner is not null &&
            ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedDocument, point.Document) &&
            owner.Documents.Contains(point.Document) && point.Document.TextRevision == revision && point.Document.CaretOffset == currentCaret,
            point.SecondaryPane);
    }
}
