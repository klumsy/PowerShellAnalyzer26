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
        if (sender is Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, DataContext: PropertyEntryViewModel entry })
        {
            await ShowInspectorCollectionEditorAsync(entry);
        }
    }

    private async Task ShowInspectorCollectionEditorAsync(PropertyEntryViewModel entry)
    {
        if (_retireInspectorCollection is not null || _edit?.Entry is { IsEditing: true } or { IsCommitting: true } ||
            DataContext is not MainWindowViewModel owner || TopLevel.GetTopLevel(this) is not Window parent ||
            owner.CaptureInspectorCollectionContext(entry) is not { } context)
        {
            return;
        }

        var runspace = context.Runspace;
        var source = runspace.InspectorSelectionSource;
        var sheetPath = runspace.SelectedInspectorEntry?.CapturedPath;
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
        }

        void OnContextChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!context.IsPublishing && (!owner.IsInspectorCollectionContextCurrent(context) ||
                source != runspace.InspectorSelectionSource || sheetPath != runspace.SelectedInspectorEntry?.CapturedPath ||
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
