using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private enum CenterLayout { Balanced, Editor, Runspace }

    private CenterLayout _centerLayout;
    private (GridLength Runspace, GridLength Editor) _balancedHeights;

    private void ConfigureCenterLayout()
    {
        DocumentArea.RevealEditorRequested += () =>
        {
            if (_centerLayout == CenterLayout.Runspace) SetCenterLayout(CenterLayout.Balanced);
        };
        RunspaceWorkspace.RevealRunspaceRequested += () =>
        {
            if (_centerLayout == CenterLayout.Editor) SetCenterLayout(CenterLayout.Balanced);
        };
    }

    private void OnShowBothCenterPanes(object? sender, RoutedEventArgs e) => SetCenterLayout(CenterLayout.Balanced);
    private void OnMaximizeEditorPane(object? sender, RoutedEventArgs e) => ShowCenterLayout(CenterLayout.Editor);
    private void OnMaximizeRunspacePane(object? sender, RoutedEventArgs e) => ShowCenterLayout(CenterLayout.Runspace);

    private bool TryHandleCenterLayoutShortcut(KeyEventArgs e)
    {
        if (e.KeyModifiers is not ((KeyModifiers.Control | KeyModifiers.Alt) or (KeyModifiers.Meta | KeyModifiers.Alt)))
            return false;
        var requested = e.Key switch { Key.Up => CenterLayout.Runspace, Key.Down => CenterLayout.Editor, _ => CenterLayout.Balanced };
        if (requested == CenterLayout.Balanced) return false;
        ShowCenterLayout(requested == _centerLayout ? CenterLayout.Balanced : requested);
        return true;
    }

    private void ShowCenterLayout(CenterLayout layout)
    {
        SetCenterLayout(layout);
        if (_centerLayout != layout) return;
        if (layout == CenterLayout.Runspace && DataContext is MainWindowViewModel { SelectedRunspace.HasPendingHostPrompt: false })
            RunspaceWorkspace.FocusCommandEntry();
        else if (layout == CenterLayout.Editor) DocumentArea.FocusActiveEditor();
    }

    private void SetCenterLayout(CenterLayout layout)
    {
        if (layout == _centerLayout)
        {
            SyncCenterLayoutMenu();
            return;
        }
        if (layout == CenterLayout.Editor && DataContext is MainWindowViewModel { SelectedRunspace.HasPendingHostPrompt: true } owner)
        {
            // Do not hide the only way to respond to a pending PowerShell input request.
            owner.StatusText = "Respond to or stop the runspace prompt before maximizing the editor.";
            SyncCenterLayoutMenu();
            return;
        }

        var rows = CenterWorkbenchGrid.RowDefinitions;
        if (_centerLayout == CenterLayout.Balanced) _balancedHeights = (rows[0].Height, rows[2].Height);
        _centerLayout = layout;
        RunspaceWorkspace.IsVisible = layout != CenterLayout.Editor;
        DocumentArea.IsVisible = layout != CenterLayout.Runspace;
        EditorSplitter.IsVisible = layout == CenterLayout.Balanced;
        rows[0].MinHeight = RunspaceWorkspace.IsVisible ? _minimumRunspaceHeight : 0;
        rows[2].MinHeight = DocumentArea.IsVisible ? _minimumEditorHeight : 0;
        rows[0].Height = layout switch
        {
            CenterLayout.Runspace => GridLength.Star, CenterLayout.Editor => new(0), _ => _balancedHeights.Runspace
        };
        rows[1].Height = new(layout == CenterLayout.Balanced ? SplitterWidth : 0);
        rows[2].Height = layout switch
        {
            CenterLayout.Editor => GridLength.Star, CenterLayout.Runspace => new(0), _ => _balancedHeights.Editor
        };
        SyncCenterLayoutMenu();
    }

    private void SyncCenterLayoutMenu()
    {
        CenterShowBothMenuItem.IsChecked = _centerLayout == CenterLayout.Balanced;
        CenterMaximizeEditorMenuItem.IsChecked = _centerLayout == CenterLayout.Editor;
        CenterMaximizeRunspaceMenuItem.IsChecked = _centerLayout == CenterLayout.Runspace;
    }
}
