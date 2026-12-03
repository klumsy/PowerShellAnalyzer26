using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const int MaximumStoredGroup = 4_096;
    private ResultVariableWindow? _resultVariableWindow;

    private bool CanStoreResultVariable(RunspaceTabViewModel runspace, object model) =>
        !runspace.IsBusy && !runspace.IsDebuggerStopped && model is
        (ResultTreeNodeViewModel or HierarchicalResultNodeViewModel { RawValue: not null, IsPlaceholder: false, IsContinuation: false });

    private async Task ShowResultVariableAsync(TreeDataGrid grid, RunspaceTabViewModel runspace, IRow row)
    {
        if (_resultVariableWindow is not null || row is not IModelIndexableRow { ModelIndexPath: var path, Model: { } model } ||
            !CanStoreResultVariable(runspace, model) ||
            grid.Source is not { } source || this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window)
            return;

        var history = runspace.ResultHistory;
        if (!TryCaptureResultVariable(model, out var value, out var summary, out var count))
        {
            owner.StatusText = $"Select a result or a group of up to {MaximumStoredGroup:N0} captured results.";
            return;
        }

        await StoreCapturedResultsAsync(window, owner, runspace, history, value, summary, count, IsTargetCurrent, fromMarks: false);

        bool IsTargetCurrent() => IsCurrentResultActionGrid(grid, runspace) && ReferenceEquals(grid.Source, source) &&
            CanStoreResultVariable(runspace, model) && OwnsModel(path) &&
            (model is not HierarchicalResultNodeViewModel item || ReferenceEquals(item.RawValue, value));

        bool OwnsModel(IndexPath index) => source switch
        {
            HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> grouped =>
                grouped.TryGetModelAt(index, out var groupNode) && ReferenceEquals(groupNode, model),
            HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> hierarchy =>
                hierarchy.TryGetModelAt(index, out var node) && ReferenceEquals(node, model),
            _ => false
        };
    }

    private async Task StoreCapturedResultsAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace,
        CancellationTokenSource history, object? value, string summary, int? count, Func<bool> isTargetCurrent, bool fromMarks,
        string? title = null, CancellationToken targetLifetime = default)
    {
        if (_resultVariableWindow is not null || !window.IsVisible || !ReferenceEquals(owner.SelectedRunspace, runspace) ||
            !ReferenceEquals(runspace.ResultHistory, history) || !isTargetCurrent() ||
            runspace.Session.CaptureResultVariableContext() is not { } context)
            return;

        using var retired = CancellationTokenSource.CreateLinkedTokenSource(history.Token, targetLifetime);
        var commandWasEmpty = string.IsNullOrWhiteSpace(runspace.CommandText);
        var commandRevision = runspace.CommandTextRevision;
        var dialog = new ResultVariableWindow(summary, count is not null, StoreAsync,
            title: title ?? (fromMarks ? "Store Marked Results in Variable" : null));
        _resultVariableWindow = dialog;
        owner.PropertyChanged += OwnerChanged;
        runspace.PropertyChanged += RunspaceChanged;
        window.DataContextChanged += Retire;
        string? variable;
        try
        {
            variable = await dialog.ShowDialog<string?>(window);
        }
        finally
        {
            _resultVariableWindow = null;
            owner.PropertyChanged -= OwnerChanged;
            runspace.PropertyChanged -= RunspaceChanged;
            window.DataContextChanged -= Retire;
        }

        if (variable is not null && IsCurrent())
        {
            var name = "$" + variable;
            owner.StatusText = count is { } length ? $"Stored {length:N0} results in {name}." : $"Stored the result in {name}.";
            if (commandWasEmpty && commandRevision == runspace.CommandTextRevision)
            {
                runspace.CommandText = name;
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(owner.SelectedRunspace, runspace) && runspace.CommandText == name && FocusCommandEntry())
                        CommandBox.CaretIndex = name.Length;
                }, DispatcherPriority.Loaded);
            }
        }

        async Task<ResultVariableAssignment> StoreAsync(string name, CancellationToken closeToken)
        {
            if (!IsCurrent()) return ResultVariableAssignment.Unavailable;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(retired.Token, closeToken);
            try
            {
                return await runspace.Session.TryStoreResultVariableAsync(context, name, value, request.Token);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                return ResultVariableAssignment.Unavailable;
            }
        }

        bool IsCurrent() => !retired.IsCancellationRequested && window.IsVisible && ReferenceEquals(window.DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && ReferenceEquals(runspace.ResultHistory, history) &&
            isTargetCurrent();

        void OwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) retired.Cancel();
        }
        void RunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped) or
                nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.IsTraceResultsMode) ||
                fromMarks && args.PropertyName == nameof(RunspaceTabViewModel.MarkedResultCount) ||
                !fromMarks && args.PropertyName is (nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or
                    nameof(RunspaceTabViewModel.HierarchicalResultsTreeSource))) retired.Cancel();
        }
        void Retire(object? sender, EventArgs args) => retired.Cancel();
    }

    private static bool TryCaptureResultVariable(object model, out object? value, out string summary, out int? count)
    {
        value = null;
        count = null;
        summary = string.Empty;
        switch (model)
        {
            case ResultTreeNodeViewModel { Row: { } row }:
                value = row.Source;
                summary = $"Output #{row.OutputIndex + 1}";
                return true;
            case HierarchicalResultNodeViewModel { RawValue: { } raw, IsPlaceholder: false, IsContinuation: false } hierarchy:
                value = raw;
                summary = $"Result: {hierarchy.Name}";
                return true;
            case ResultTreeNodeViewModel { IsGroup: true } group:
                var items = new List<object?>();
                if (!ReadGroup(group) || items.Count == 0) return false;
                value = items.ToArray();
                count = items.Count;
                summary = $"{group.Label}: {count:N0} results in grid order, including collapsed rows.";
                return true;

                bool ReadGroup(ResultTreeNodeViewModel node)
                {
                    if (node.Row is { } item)
                    {
                        if (items.Count == MaximumStoredGroup) return false;
                        items.Add(item.Source);
                        return true;
                    }
                    return node.Children.All(ReadGroup);
                }
            default:
                return false;
        }
    }
}
