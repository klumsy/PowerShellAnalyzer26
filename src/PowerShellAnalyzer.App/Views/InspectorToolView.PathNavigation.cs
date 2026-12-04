using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private enum InspectorPathDestination { Automatic, Sheet, Tree }

    private InspectorPathPickerWindow? _inspectorPathPicker;

    internal bool TryHandleInspectorPathShortcut()
    {
        if (!IsKeyboardFocusWithin) return false;
        if (!HasActiveInspectorEdit) _ = ShowInspectorPathPickerAsync();
        return true;
    }

    private async void OnGoToCapturedInspectorPathClick(object? sender, RoutedEventArgs e) =>
        await ShowInspectorPathPickerAsync();

    private async Task ShowInspectorPathPickerAsync()
    {
        if (_inspectorPathPicker is not null || HasActiveInspectorEdit ||
            DataContext is not MainWindowViewModel owner || TopLevel.GetTopLevel(this) is not MainWindow parent ||
            GetCurrentPropertySheetRunspace() is not
                { InspectedTarget: { } target, CurrentInspectorSnapshot: { } snapshot, IsRetired: false } runspace)
            return;

        var projection = runspace.PropertyTree;
        if (!CurrentTarget()) return;
        var visible = PropertyPaths(projection);
        var paths = CapturedPaths(snapshot.Tree).GroupBy(path => path.Path, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single() with { HiddenByFilter = !visible.Contains(group.Key) }).ToArray();
        if (paths.Length == 0) return;

        var dialog = _inspectorPathPicker = new InspectorPathPickerWindow(paths, runspace.SelectedPropertyPath,
            $"{runspace.Name} / {target.PickerIdentity}");
        owner.PropertyChanged += Validate;
        runspace.PropertyChanged += Validate;
        DataContextChanged += Validate;
        DetachedFromVisualTree += Validate;
        try
        {
            if (await dialog.ShowDialog<InspectorPathChoice?>(parent) is not { } picked || !CurrentProjection()) return;
            if (picked.HiddenByFilter) runspace.InspectorSearchText = string.Empty;
            var destinationProjection = runspace.PropertyTree;
            Dispatcher.UIThread.Post(() =>
            {
                if (CurrentTarget() && ReferenceEquals(runspace.PropertyTree, destinationProjection))
                    RevealInspectorCapturedPath(owner, runspace, picked.Path);
            }, DispatcherPriority.Background);
        }
        finally
        {
            owner.PropertyChanged -= Validate;
            runspace.PropertyChanged -= Validate;
            DataContextChanged -= Validate;
            DetachedFromVisualTree -= Validate;
            _inspectorPathPicker = null;
        }

        bool CurrentTarget() => ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedRunspace, runspace) &&
            !HasActiveInspectorEdit && IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(this), parent) &&
            !runspace.IsRetired && ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) &&
            ReferenceEquals(runspace.InspectedTarget, target) && ReferenceEquals(runspace.SelectedInspectorTarget, target);

        bool CurrentProjection() => CurrentTarget() && ReferenceEquals(runspace.PropertyTree, projection);

        void Validate(object? sender, EventArgs e)
        {
            if (dialog.IsVisible && !CurrentProjection()) dialog.Close(null);
        }

        static HashSet<string> PropertyPaths(IEnumerable<PropertyNodeViewModel> nodes)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            Collect(nodes);
            return found;

            void Collect(IEnumerable<PropertyNodeViewModel> branch)
            {
                foreach (var node in branch)
                {
                    if (node.CapturedPath is { } path && !node.IsCollectionPage) found.Add(path);
                    Collect(node.Children);
                }
            }
        }

        static IEnumerable<InspectorPathChoice> CapturedPaths(IEnumerable<ObjectInspectionNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.CapturedPath is { } path) yield return new(path, node.TypeName, false);
                foreach (var child in CapturedPaths(node.Children)) yield return child;
            }
        }
    }

    private bool RevealInspectorCapturedPath(MainWindowViewModel owner, RunspaceTabViewModel runspace, string path,
        InspectorPathDestination destination = InspectorPathDestination.Automatic)
    {
        if (HasActiveInspectorEdit || !ReferenceEquals(owner.SelectedRunspace, runspace) ||
            runspace.FindInspectorTreeTrail(path) is not { Count: > 0 } trail)
            return false;

        if (destination != InspectorPathDestination.Tree && RevealInspectorPathInSheet(owner, runspace, trail)) return true;
        if (destination != InspectorPathDestination.Sheet && HasRoomForInspectorTree() &&
            RevealInspectorTreePath(owner, runspace, trail, selectNode: true, requireCurrentSelection: true))
            return true;
        owner.StatusText = destination == InspectorPathDestination.Sheet ? "This path is not available in the current property sheet." :
            "Resize Properties to show this captured path in Details.";
        return false;
    }

    private bool RevealInspectorPathInSheet(MainWindowViewModel owner, RunspaceTabViewModel runspace,
        IReadOnlyList<PropertyNodeViewModel> trail)
    {
        var snapshot = runspace.CurrentInspectorSnapshot;
        if (!runspace.CanRevealInspectorSheetTrail(trail) || !ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace))
            return false;

        // A categorized sheet may hide the root property even though its captured children still exist.
        if (!RunspaceTabViewModel.IsInlineRootCollection(trail[0]) && !runspace.InspectorEntries.Any(entry => entry.CapturedPath == trail[1].CapturedPath) &&
            runspace.CapturedInspectorEntries.FirstOrDefault(entry => entry.CapturedPath == trail[1].CapturedPath) is { IsPinned: false } root &&
            runspace.InspectorSheetItems.OfType<InspectorCategoryHeader>().FirstOrDefault(header => !header.IsExpanded &&
                header.Name.Equals(root.Category ?? "Misc", StringComparison.OrdinalIgnoreCase)) is { } collapsed)
        {
            owner.SetInspectorCategoryExpanded(runspace, collapsed, expanded: true);
        }

        if (!ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) ||
            runspace.ExpandInspectorSheetTrail(trail) is not { } row ||
            !ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace)) return false;

        SelectInlineSheetRow(runspace, row);
        // A previously selected row can retain its highlight while the Details tree owns Copy Path.
        if (row is PropertyEntryViewModel entry && ReferenceEquals(runspace.SelectedInspectorEntry, entry))
            MainWindowViewModel.ActivateInspectorSheetSelection(runspace);
        else if (row is InspectorInlineRowViewModel nested)
            MainWindowViewModel.ActivateInspectorInlineRow(runspace, nested);
        return true;
    }
}
