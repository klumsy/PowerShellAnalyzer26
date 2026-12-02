using System.ComponentModel;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointsWindow
{
    private bool _transferringSet;

    private async void OnImportBreakpointSet(object? sender, RoutedEventArgs args) => await TransferBreakpointSetAsync(false);
    private async void OnExportBreakpointSet(object? sender, RoutedEventArgs args) => await TransferBreakpointSetAsync(true);

    private async Task TransferBreakpointSetAsync(bool export)
    {
        if (_transferringSet || Owner is not MainWindow main ||
            DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } owner) return;
        if (runspace.IsBusy || runspace.IsDebuggerStopped || owner.CaptureBreakpointEditContext(runspace) is not { } context)
        {
            runspace.StatusText = "Wait for the runspace to be idle before transferring breakpoint sets.";
            return;
        }
        if (App.Services?.GetService<IBreakpointSetStore>() is not { } store) return;

        var root = owner.WorkspaceFolderPath;
        var revision = owner.DefinitionWorkspaceRevision;
        using var request = new CancellationTokenSource();
        Closed += Retire;
        DataContextChanged += Retire;
        owner.PropertyChanged += OnOwnerChanged;
        _transferringSet = true;
        try
        {
            if (export)
            {
                RefreshBreakpointFilter();
                var selected = BreakpointGrid.SelectedItems.OfType<BreakpointViewModel>().ToArray();
                var targets = owner.CaptureBreakpointSetTargets(runspace, selected.Length > 0 ? selected : runspace.Breakpoints);
                var saved = await runspace.Session.TryExportBreakpointSetAsync(root, targets, context, request.Token);
                if (!IsCurrent()) return;
                if (saved is null) { runspace.StatusText = "Breakpoint definitions changed. Export them again."; return; }
                if (saved.Entries.Count == 0)
                {
                    runspace.StatusText = "No eligible breakpoint definitions. Use workspace-owned points with verified saved source.";
                    return;
                }
                if (saved.Entries.Count > PortableBreakpointEntry.MaximumEntries)
                {
                    runspace.StatusText = $"Select at most {PortableBreakpointEntry.MaximumEntries} definitions to export in one set.";
                    return;
                }
                var path = await main.PickBreakpointSetFileAsync(owner, this, true);
                if (path is null || !IsCurrent()) return;
                await store.WriteNewAsync(path, saved.Entries, request.Token);
                if (IsCurrent()) runspace.StatusText = $"Exported {saved.Entries.Count} breakpoint definitions." +
                    (saved.Skipped == 0 ? "" : $" Skipped {saved.Skipped} ineligible definitions.");
            }
            else
            {
                var path = await main.PickBreakpointSetFileAsync(owner, this, false);
                if (path is null || !IsCurrent()) return;
                var entries = await store.ReadAsync(path, request.Token);
                var rows = await runspace.Session.TryReviewBreakpointSetAsync(root, entries, context, request.Token);
                if (!IsCurrent()) return;
                if (rows is null) { runspace.StatusText = "The runspace changed. Reopen the set to review it."; return; }
                var review = new BreakpointSetReviewWindow(runspace.Name, rows);
                await ShowBreakpointEditorAsync(review);
                if (!review.Confirmed || !IsCurrent()) return;
                var approved = rows.Where(row => row.Reason is null).Select(row => row.Entry).ToArray();
                var result = await runspace.Session.TryImportBreakpointSetAsync(root, approved, context, request.Token);
                if (result is not null) owner.PublishImportedBreakpointSet(runspace, result);
                else if (IsCurrent()) runspace.StatusText = "The runspace, source, or breakpoint definitions changed. Nothing was imported.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or NotSupportedException)
        {
            if (IsCurrent()) runspace.StatusText = $"Breakpoint set transfer failed: {error.Message}";
        }
        finally
        {
            _transferringSet = false;
            Closed -= Retire;
            DataContextChanged -= Retire;
            owner.PropertyChanged -= OnOwnerChanged;
        }

        bool IsCurrent() => !request.IsCancellationRequested && IsVisible && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && root == owner.WorkspaceFolderPath && revision == owner.DefinitionWorkspaceRevision;
        void Retire(object? sender, EventArgs args) => request.Cancel();
        void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(MainWindowViewModel.SelectedRunspace) or nameof(MainWindowViewModel.WorkspaceFolderPath))
                request.Cancel();
        }
    }
}
