using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private Action? _retireInspectorCollection;

    private async void OnInspectorEditCollectionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, DataContext: { } row })
        {
            await ShowInspectorCollectionEditorAsync(row);
        }
    }

    private async Task ShowInspectorCollectionEditorAsync(object row)
    {
        if (_retireInspectorCollection is not null || _openingNestedEditor || _edit?.Entry is { IsEditing: true } or { IsCommitting: true } ||
            DataContext is not MainWindowViewModel owner || TopLevel.GetTopLevel(this) is not Window parent)
        {
            return;
        }

        if (row is PropertyNodeViewModel tree && (GetCurrentInspectorTreeRunspace() is not { } treeRunspace ||
            !SelectTreeEditorRow(treeRunspace, tree))) return;
        if (owner.CaptureInspectorCollectionContext(row) is not { } context) return;

        var runspace = context.Runspace;
        if (row is InspectorInlineRowViewModel)
        {
            if (!ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace)) return;
            SelectInlineSheetRow(runspace, row);
            if (!owner.IsInspectorCollectionContextCurrent(context)) return;
        }
        var source = runspace.InspectorSelectionSource;
        var sheetPath = runspace.SelectedInspectorEntry?.CapturedPath;
        var inlinePath = runspace.InlineSelectionPath;
        var treePath = runspace.SelectedPropertyNode?.CapturedPath;
        using var lifetime = new CancellationTokenSource();
        InspectorCollectionEditorWindow? dialog = null;
        InspectorCollectionEditDraft? draft = null;
        _retireInspectorCollection = Retire;
        owner.PropertyChanged += OnContextChanged;
        runspace.PropertyChanged += OnContextChanged;
        try
        {
            draft = await owner.OpenInspectorCollectionAsync(context, lifetime.Token);
            if (lifetime.IsCancellationRequested)
            {
                return;
            }
            if (draft is null)
            {
                owner.RefreshUnavailableInspectorCollection(context);
                return;
            }

            dialog = new InspectorCollectionEditorWindow(draft, async (items, token) =>
            {
                if (row is PropertyNodeViewModel && !IsCurrentTreeEditorSelection(runspace, context.Path))
                    return "The collection is no longer selected in Details.";
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
                return await owner.ApplyInspectorCollectionAsync(context, draft, items, linked.Token);
            });
            var requestActivation = parent.IsActive && dialog.ShowActivated;
            var dismissed = dialog.ShowDialog(parent);
            // Some window managers map an owned modal without activating it.
            if (requestActivation && dialog.IsVisible && !dialog.IsActive)
            {
                dialog.Activate();
            }
            await dismissed;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!lifetime.IsCancellationRequested && owner.IsInspectorCollectionContextCurrent(context))
            {
                runspace.InspectionStatus = $"Could not open Edit Items: {error.Message}";
            }
        }
        finally
        {
            if (draft is not null)
            {
                MainWindowViewModel.DiscardInspectorCollection(context, draft);
            }
            owner.PropertyChanged -= OnContextChanged;
            runspace.PropertyChanged -= OnContextChanged;
            _retireInspectorCollection = null;
            if (row is InspectorInlineRowViewModel && dialog is not null && !lifetime.IsCancellationRequested &&
                ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) && ReferenceEquals(runspace.InspectedTarget, context.Target) &&
                runspace.FindInlineSheetRow(context.Path) is { } current)
                SelectInlineSheetRow(runspace, current);
            if (row is PropertyNodeViewModel && dialog is not null && !lifetime.IsCancellationRequested)
                RestoreTreeEditorFocus(runspace, context.Target, context.Path);
        }

        void OnContextChanged(object? sender, PropertyChangedEventArgs args)
        {
            // The committed capture deliberately replaces the modal's starting rows.
            if (!context.IsPublishing && !context.HasPublished && (!owner.IsInspectorCollectionContextCurrent(context) ||
                source != runspace.InspectorSelectionSource || inlinePath != runspace.InlineSelectionPath || sheetPath != runspace.SelectedInspectorEntry?.CapturedPath ||
                treePath != runspace.SelectedPropertyNode?.CapturedPath))
            {
                Retire();
            }
        }

        void Retire()
        {
            if (!lifetime.IsCancellationRequested)
            {
                lifetime.Cancel();
                if (dialog?.IsVisible == true)
                {
                    dialog.Close();
                }
            }
        }
    }
}
