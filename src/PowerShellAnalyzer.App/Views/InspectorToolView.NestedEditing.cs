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

    private async Task ShowNestedInspectorEditorAsync(RunspaceTabViewModel runspace, InspectorInlineRowViewModel row)
    {
        if (_openingNestedEditor || _retireInspectorCollection is not null || HasActiveInspectorEdit ||
            row.Node is not { CanEditNestedNote: true, CapturedPath: { } path } ||
            !ReferenceEquals(runspace.FindInlineSheetRow(path), row) ||
            DataContext is not MainWindowViewModel owner || TopLevel.GetTopLevel(this) is not Window parent)
            return;

        SelectInlineSheetRow(runspace, row);
        if (owner.CaptureNestedInspectorEdit(row) is not { } context) return;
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
            if (!lifetime.IsCancellationRequested && ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
                runspace.FindInlineSheetRow(path) is { } current)
                SelectInlineSheetRow(runspace, current);
        }

        void OnContextChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (context.IsPublishing || lifetime.IsCancellationRequested || owner.IsNestedInspectorEditCurrent(context)) return;
            lifetime.Cancel();
            if (dialog?.IsVisible == true) dialog.Close();
        }
    }
}
