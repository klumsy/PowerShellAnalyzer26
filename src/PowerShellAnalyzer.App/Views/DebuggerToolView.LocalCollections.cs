using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private Action? _retireLocalCollection;

    private async void OnEditDebuggerLocalCollectionClick(object? sender, RoutedEventArgs e)
    {
        if (_retireLocalCollection is not null || TopLevel.GetTopLevel(this) is not Window window ||
            _owner is not { } owner || owner.CaptureDebuggerLocalCollection() is not { } context)
            return;

        var runspace = context.Runspace;
        var session = runspace.Session;
        using var lifetime = new CancellationTokenSource();
        var retired = false;
        InspectorCollectionEditorWindow? dialog = null;
        InspectorCollectionEditDraft? draft = null;
        _retireLocalCollection = Retire;
        owner.PropertyChanged += OnContextChanged;
        runspace.PropertyChanged += OnContextChanged;
        ViewLocalValueButton.Flyout?.Hide();
        try
        {
            draft = await session.OpenDebuggerLocalCollectionAsync(context.Stop, context.Frame.Index,
                context.Local.VariableInfo, lifetime.Token);
            if (lifetime.IsCancellationRequested || !owner.IsDebuggerLocalCollectionCurrent(context)) return;
            if (draft is null)
            {
                owner.StatusText = "The paused collection changed. Reopen it after a fresh debugger stop.";
                return;
            }
            dialog = new InspectorCollectionEditorWindow(draft, async (items, token) =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
                return await owner.ApplyDebuggerLocalCollectionAsync(context, draft, items, linked.Token);
            }, "DEBUGGER LOCALS / COLLECTION");
            var activate = window.IsActive && dialog.ShowActivated;
            var closed = dialog.ShowDialog(window);
            if (activate && dialog.IsVisible && !dialog.IsActive) dialog.Activate();
            await closed;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!lifetime.IsCancellationRequested && owner.IsDebuggerLocalCollectionCurrent(context))
                owner.StatusText = $"Could not open Edit Items: {error.Message}";
        }
        finally
        {
            retired = true;
            if (draft is not null) session.DiscardDebuggerLocalCollection(draft);
            owner.PropertyChanged -= OnContextChanged;
            runspace.PropertyChanged -= OnContextChanged;
            _retireLocalCollection = null;
            if (!lifetime.IsCancellationRequested && ReferenceEquals(owner.SelectedRunspace, runspace) &&
                ReferenceEquals(runspace.CurrentDebuggerStop, context.Stop) && ViewLocalValueButton.IsEffectivelyVisible &&
                ViewLocalValueButton.IsEnabled)
                ViewLocalValueButton.Focus();
        }

        void OnContextChanged(object? changed, PropertyChangedEventArgs args)
        {
            if (!context.IsPublishing && !owner.IsDebuggerLocalCollectionCurrent(context)) Retire();
        }

        void Retire()
        {
            if (retired) return;
            retired = true;
            lifetime.Cancel();
            if (dialog?.IsVisible == true) dialog.Close();
        }
    }
}
