using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private async void OnInspectorTreeEditClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PropertyNodeViewModel node, IsEffectivelyEnabled: true, IsEffectivelyVisible: true })
            await OpenInspectorTreeEditorAsync(node);
    }

    private Task OpenInspectorTreeEditorAsync(PropertyNodeViewModel node)
    {
        if (GetCurrentInspectorTreeRunspace() is not { } runspace || runspace.IsBusy || runspace.IsDebuggerStopped ||
            !InspectorDetailsTree.IsEffectivelyVisible || FindTreeEditorRow(node) is null)
            return Task.CompletedTask;
        return node.TreeEditKind switch
        {
            InspectorTreeEditKind.Items => ShowInspectorCollectionEditorAsync(node),
            InspectorTreeEditKind.Value => ShowNestedInspectorEditorAsync(runspace, node),
            _ => Task.CompletedTask
        };
    }

    private bool SelectTreeEditorRow(RunspaceTabViewModel runspace, PropertyNodeViewModel node)
    {
        if (!ReferenceEquals(GetCurrentInspectorTreeRunspace(), runspace) || !InspectorDetailsTree.IsEffectivelyVisible ||
            node.CapturedPath is not { } path || !ReferenceEquals(runspace.FindInspectorTreeNode(path), node) ||
            FindTreeEditorRow(node) is not { } row) return false;

        InspectorDetailsTree.SetCurrentValue(TreeView.SelectedItemProperty, node);
        if (!ReferenceEquals(runspace.SelectedPropertyNode, node)) return false;
        MainWindowViewModel.ActivateInspectorTreeSelection(runspace);
        row.Focus(NavigationMethod.Tab);
        return IsCurrentTreeEditorSelection(runspace, path);
    }

    private bool IsCurrentTreeEditorSelection(RunspaceTabViewModel runspace, string path) =>
        InspectorDetailsTree.IsEffectivelyVisible && ReferenceEquals(GetCurrentInspectorTreeRunspace(), runspace) &&
        runspace.InspectorSelectionSource == InspectorSelectionOrigin.Tree && runspace.SelectedPropertyNode is { } node &&
        node.CapturedPath == path && ReferenceEquals(InspectorDetailsTree.SelectedItem, node);

    private TreeViewItem? FindTreeEditorRow(PropertyNodeViewModel node) =>
        InspectorDetailsTree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, node));

    private void RestoreTreeEditorFocus(RunspaceTabViewModel runspace, InspectorTargetViewModel target, string path)
    {
        // Applying replaces the tree containers. Focus the replacement only if no other control took focus.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(runspace.InspectedTarget, target) || !IsCurrentTreeEditorSelection(runspace, path) ||
                runspace.SelectedPropertyNode is not { } node || TopLevel.GetTopLevel(this)?.FocusManager is not { } focus ||
                FindTreeEditorRow(node) is not { } row)
                return;
            if (focus.GetFocusedElement() is Control and not TopLevel and { } focused &&
                TopLevel.GetTopLevel(focused) is not null && !InspectorDetailsTree.IsKeyboardFocusWithin)
                return;
            if (row.Focus(NavigationMethod.Tab)) GetInspectorActionAnchor(row)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
