using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private Action? _retireLocalEdit;

    private async void OnEditDebuggerLocalCollectionClick(object? sender, RoutedEventArgs e) =>
        await ShowLocalEditorAsync(collection: true);

    private async void OnSetDebuggerLocalValueClick(object? sender, RoutedEventArgs e) =>
        await ShowLocalEditorAsync(collection: false);

    private async Task ShowLocalEditorAsync(bool collection)
    {
        if (_retireLocalEdit is not null || TopLevel.GetTopLevel(this) is not Window window ||
            _owner is not { } owner || owner.CaptureDebuggerLocalEdit(collection) is not { } context)
            return;

        var runspace = context.Runspace;
        var session = runspace.Session;
        using var lifetime = new CancellationTokenSource();
        var retired = false;
        Window? dialog = null;
        InspectorCollectionEditDraft? draft = null;
        _retireLocalEdit = Retire;
        owner.PropertyChanged += OnContextChanged;
        runspace.PropertyChanged += OnContextChanged;
        ViewLocalValueButton.Flyout?.Hide();
        try
        {
            if (collection)
            {
                draft = await session.OpenDebuggerLocalCollectionAsync(context.Stop, context.Frame.Index,
                    context.Local.VariableInfo, lifetime.Token);
                if (lifetime.IsCancellationRequested || !owner.IsDebuggerLocalEditCurrent(context)) return;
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
            }
            else
            {
                dialog = new DebuggerLocalValueWindow(context.Local, context.Frame, async (text, token) =>
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
                    return await owner.SetDebuggerLocalValueAsync(context, text, linked.Token);
                });
            }
            var activate = window.IsActive && dialog.ShowActivated;
            var closed = dialog.ShowDialog(window);
            if (activate && dialog.IsVisible && !dialog.IsActive) dialog.Activate();
            await closed;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!lifetime.IsCancellationRequested && owner.IsDebuggerLocalEditCurrent(context))
                owner.StatusText = $"Could not open the local value editor: {error.Message}";
        }
        finally
        {
            retired = true;
            if (draft is not null) session.DiscardDebuggerLocalCollection(draft);
            owner.PropertyChanged -= OnContextChanged;
            runspace.PropertyChanged -= OnContextChanged;
            _retireLocalEdit = null;
            if (!lifetime.IsCancellationRequested && ReferenceEquals(owner.SelectedRunspace, runspace) &&
                ReferenceEquals(runspace.CurrentDebuggerStop, context.Stop) && ViewLocalValueButton.IsEffectivelyVisible &&
                ViewLocalValueButton.IsEnabled)
                ViewLocalValueButton.Focus();
        }

        void OnContextChanged(object? changed, PropertyChangedEventArgs args)
        {
            if (!context.IsPublishing && !owner.IsDebuggerLocalEditCurrent(context)) Retire();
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
