using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private bool _openingNestedEditor;

    private async void OnSetNestedInspectorValueClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                DataContext: InspectorInlineRowViewModel row } && GetCurrentPropertySheetRunspace() is { } runspace)
            await ShowNestedInspectorEditorAsync(runspace, row);
    }

    private async Task ShowNestedInspectorEditorAsync(RunspaceTabViewModel runspace, object row)
    {
        if (_openingNestedEditor || _retireInspectorCollection is not null || HasActiveInspectorEdit ||
            DataContext is not MainWindowViewModel owner || TopLevel.GetTopLevel(this) is not Window parent)
            return;

        if (row is InspectorInlineRowViewModel { Node: { CanEditNestedNote: true, CapturedPath: { } inlinePath } } inline &&
            ReferenceEquals(runspace.FindInlineSheetRow(inlinePath), inline))
            SelectInlineSheetRow(runspace, inline);
        else if (row is not PropertyNodeViewModel { TreeEditKind: InspectorTreeEditKind.Value } tree ||
            !SelectTreeEditorRow(runspace, tree))
            return;

        if (owner.CaptureNestedInspectorEdit(row) is not { } context) return;
        var path = context.Path;
        var session = runspace.Session;
        using var lifetime = new CancellationTokenSource();
        InspectorNestedNoteDraft? draft = null;
        DebuggerLocalValueWindow? dialog = null;
        _openingNestedEditor = true;
        owner.PropertyChanged += OnContextChanged;
        runspace.PropertyChanged += OnContextChanged;
        try
        {
            draft = await session.OpenInspectorNestedNoteEditAsync(context.Target.RawValue, context.Snapshot, path, lifetime.Token);
            if (lifetime.IsCancellationRequested || !owner.IsNestedInspectorEditCurrent(context)) return;
            if (draft is null)
            {
                runspace.InspectionStatus = "The captured property changed. Refresh Properties and try again.";
                return;
            }
            dialog = new DebuggerLocalValueWindow(draft, async (text, token) =>
            {
                if (row is PropertyNodeViewModel && !IsCurrentTreeEditorSelection(runspace, path))
                    return "The property is no longer selected in Details.";
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
                return await owner.ApplyNestedInspectorEditAsync(context, draft, text, linked.Token);
            });
            var activate = parent.IsActive && dialog.ShowActivated;
            var closed = dialog.ShowDialog(parent);
            if (activate && dialog.IsVisible && !dialog.IsActive) dialog.Activate();
            await closed;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!lifetime.IsCancellationRequested && owner.IsNestedInspectorEditCurrent(context))
                runspace.InspectionStatus = $"Could not open Set Value: {error.Message}";
        }
        finally
        {
            if (draft is not null) session.DiscardInspectorNestedNoteEdit(draft);
            owner.PropertyChanged -= OnContextChanged;
            runspace.PropertyChanged -= OnContextChanged;
            _openingNestedEditor = false;
            if (!lifetime.IsCancellationRequested)
            {
                if (row is InspectorInlineRowViewModel && ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
                    runspace.FindInlineSheetRow(path) is { } current)
                    SelectInlineSheetRow(runspace, current);
                if (row is PropertyNodeViewModel && dialog is not null)
                    RestoreTreeEditorFocus(runspace, context.Target, path);
            }
        }

        void OnContextChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (context.IsPublishing || lifetime.IsCancellationRequested || owner.IsNestedInspectorEditCurrent(context)) return;
            lifetime.Cancel();
            if (dialog?.IsVisible == true) dialog.Close();
        }
    }
}
