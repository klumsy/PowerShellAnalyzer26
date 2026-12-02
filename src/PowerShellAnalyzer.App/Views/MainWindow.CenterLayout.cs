using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkbenchCenterMode _centerLayout;
    private (GridLength Runspace, GridLength Editor) _balancedHeights;

    private void ConfigureCenterLayout()
    {
        TrackCenterSplitter();
        DocumentArea.RevealEditorRequested += () =>
        {
            if (_centerLayout == WorkbenchCenterMode.Runspace) SetCenterLayout(WorkbenchCenterMode.Balanced);
        };
        RunspaceWorkspace.RevealRunspaceRequested += () =>
        {
            if (_centerLayout == WorkbenchCenterMode.Editor) SetCenterLayout(WorkbenchCenterMode.Balanced);
        };
    }

    private void TrackCenterSplitter()
    {
        var rows = CenterWorkbenchGrid.RowDefinitions;
        (GridLength, GridLength) beforeDrag = default;
        (GridLength, GridLength) beforeKey = default;
        EditorSplitter.AddHandler(Thumb.DragStartedEvent, (_, _) =>
        {
            beforeDrag = Weights();
            if (_trackedViewModel?.IsRestoringWorkspaceSession == true) NoteWorkbenchLayoutChange();
        }, handledEventsToo: true);
        EditorSplitter.AddHandler(Thumb.DragCompletedEvent, (_, _) =>
        {
            if (_centerLayout == WorkbenchCenterMode.Balanced && beforeDrag != Weights()) NoteWorkbenchLayoutChange();
        }, handledEventsToo: true);
        EditorSplitter.AddHandler(KeyDownEvent, (_, _) => beforeKey = Weights(), RoutingStrategies.Tunnel);
        EditorSplitter.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.Up or Key.Down && EditorSplitter.IsFocused && beforeKey != Weights())
                NoteWorkbenchLayoutChange();
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        (GridLength, GridLength) Weights() => (rows[0].Height, rows[2].Height);
    }

    private void OnShowBothCenterPanes(object? sender, RoutedEventArgs e) => SetCenterLayout(WorkbenchCenterMode.Balanced);
    private void OnMaximizeEditorPane(object? sender, RoutedEventArgs e) => ShowCenterLayout(WorkbenchCenterMode.Editor);
    private void OnMaximizeRunspacePane(object? sender, RoutedEventArgs e) => ShowCenterLayout(WorkbenchCenterMode.Runspace);

    private bool TryHandleCenterLayoutShortcut(KeyEventArgs e)
    {
        if (e.KeyModifiers is not ((KeyModifiers.Control | KeyModifiers.Alt) or (KeyModifiers.Meta | KeyModifiers.Alt)))
            return false;
        var requested = e.Key switch { Key.Up => WorkbenchCenterMode.Runspace, Key.Down => WorkbenchCenterMode.Editor, _ => WorkbenchCenterMode.Balanced };
        if (requested == WorkbenchCenterMode.Balanced) return false;
        ShowCenterLayout(requested == _centerLayout ? WorkbenchCenterMode.Balanced : requested);
        return true;
    }

    private void ShowCenterLayout(WorkbenchCenterMode layout)
    {
        SetCenterLayout(layout);
        if (_centerLayout != layout) return;
        if (layout == WorkbenchCenterMode.Runspace && DataContext is MainWindowViewModel { SelectedRunspace.HasPendingHostPrompt: false })
            RunspaceWorkspace.FocusCommandEntry();
        else if (layout == WorkbenchCenterMode.Editor) DocumentArea.FocusActiveEditor();
    }

    private void SetCenterLayout(WorkbenchCenterMode layout)
    {
        if (layout == _centerLayout)
        {
            SyncCenterLayoutMenu();
            return;
        }
        if (layout == WorkbenchCenterMode.Editor && DataContext is MainWindowViewModel { SelectedRunspace.HasPendingHostPrompt: true } owner)
        {
            // Do not hide the only way to respond to a pending PowerShell input request.
            owner.StatusText = "Respond to or stop the runspace prompt before maximizing the editor.";
            SyncCenterLayoutMenu();
            return;
        }

        var rows = CenterWorkbenchGrid.RowDefinitions;
        if (_centerLayout == WorkbenchCenterMode.Balanced) _balancedHeights = (rows[0].Height, rows[2].Height);
        _centerLayout = layout;
        RunspaceWorkspace.IsVisible = layout != WorkbenchCenterMode.Editor;
        DocumentArea.IsVisible = layout != WorkbenchCenterMode.Runspace;
        EditorSplitter.IsVisible = layout == WorkbenchCenterMode.Balanced;
        rows[0].MinHeight = RunspaceWorkspace.IsVisible ? _minimumRunspaceHeight : 0;
        rows[2].MinHeight = DocumentArea.IsVisible ? _minimumEditorHeight : 0;
        rows[0].Height = layout switch
        {
            WorkbenchCenterMode.Runspace => GridLength.Star, WorkbenchCenterMode.Editor => new(0), _ => _balancedHeights.Runspace
        };
        rows[1].Height = new(layout == WorkbenchCenterMode.Balanced ? SplitterWidth : 0);
        rows[2].Height = layout switch
        {
            WorkbenchCenterMode.Editor => GridLength.Star, WorkbenchCenterMode.Runspace => new(0), _ => _balancedHeights.Editor
        };
        SyncCenterLayoutMenu();
        NoteWorkbenchLayoutChange();
    }

    private void SyncCenterLayoutMenu()
    {
        CenterShowBothMenuItem.IsChecked = _centerLayout == WorkbenchCenterMode.Balanced;
        CenterMaximizeEditorMenuItem.IsChecked = _centerLayout == WorkbenchCenterMode.Editor;
        CenterMaximizeRunspaceMenuItem.IsChecked = _centerLayout == WorkbenchCenterMode.Runspace;
    }
}
