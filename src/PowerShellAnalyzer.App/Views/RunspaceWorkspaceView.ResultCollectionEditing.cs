using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private bool _resultCollectionOpen;

    private void AddResultCollectionAction(ContextMenu menu, TreeDataGrid grid, RunspaceTabViewModel runspace, IndexPath path,
        HierarchicalResultNodeViewModel node, Func<bool> menuIsCurrent)
    {
        if (_resultCollectionOpen || this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            owner.CaptureResultCollection(runspace, path, node) is not { } context) return;

        var item = new MenuItem { Header = "Edit Collection Items...", StaysOpenOnClick = true };
        item.Click += async (_, _) =>
        {
            var current = menuIsCurrent();
            menu.Close();
            if (current) await ShowResultCollectionAsync(window, owner, grid, context);
        };
        menu.Items.Add(item);
    }

    private async Task ShowResultCollectionAsync(MainWindow window, MainWindowViewModel owner, TreeDataGrid grid,
        MainWindowViewModel.ResultCollectionContext context)
    {
        var runspace = context.Runspace;
        if (_resultCollectionOpen || !owner.IsResultCollectionCurrent(context) ||
            !IsCurrentResultActionGrid(grid, runspace) || context.Source.RowSelection is not ITreeDataGridRowSelectionModel selection)
            return;

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.History.Token);
        var node = context.Route[^1];
        var parent = context.Route[^2];
        var selected = selection.SelectedItem;
        var applying = false;
        _resultCollectionOpen = true;
        selection.SelectionChanged += Retire;
        window.DataContextChanged += Retire;
        window.Closed += Retire;
        owner.PropertyChanged += OnContextChange;
        runspace.PropertyChanged += OnContextChange;
        node.PropertyChanged += OnNodeChange;
        parent.PropertyChanged += OnNodeChange;
        InspectorCollectionEditDraft? draft = null;
        var opened = false;
        try
        {
            draft = await owner.OpenResultCollectionAsync(context, lifetime.Token);
            if (!IsCurrent()) return;
            if (draft is null)
            {
                owner.StatusText = "This collection cannot be edited from the capture. It may have changed or exceed the edit limits.";
                return;
            }

            var dialog = new InspectorCollectionEditorWindow(draft, async (submission, token) =>
            {
                if (!IsCurrent()) return "The captured collection changed. Reopen Edit Collection Items.";
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
                applying = true;
                try { return await owner.ApplyResultCollectionAsync(context, draft, submission, linked.Token); }
                finally { applying = false; }
            }, $"RESULTS / OUTPUT {context.RowPath[0] + 1}");
            using var retire = lifetime.Token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            var requestActivation = window.IsActive && dialog.ShowActivated;
            var dismissed = dialog.ShowDialog(window);
            opened = true;
            if (requestActivation && dialog.IsVisible && !dialog.IsActive) dialog.Activate();
            await dismissed;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent()) owner.StatusText = $"Could not open Edit Collection Items. {error.Message}";
        }
        finally
        {
            if (draft is not null) runspace.Session.DiscardInspectorCollectionEdit(draft);
            _resultCollectionOpen = false;
            selection.SelectionChanged -= Retire;
            window.DataContextChanged -= Retire;
            window.Closed -= Retire;
            owner.PropertyChanged -= OnContextChange;
            runspace.PropertyChanged -= OnContextChange;
            node.PropertyChanged -= OnNodeChange;
            parent.PropertyChanged -= OnNodeChange;

            if (opened && !lifetime.IsCancellationRequested && owner.IsResultCollectionViewCurrent(context) &&
                ReferenceEquals(selection.SelectedItem, selected) && ReferenceEquals(selected, node) &&
                (window.FocusManager?.GetFocusedElement() is null or TopLevel || grid.IsFocused) &&
                context.Source.Rows.ModelIndexToRowIndex(context.RowPath) is >= 0 and var index &&
                grid.RowsPresenter?.BringIntoView(index) is TreeDataGridRow row && ReferenceEquals(row.Model, node))
                row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
        }

        bool IsCurrent() => !lifetime.IsCancellationRequested && ReferenceEquals(window.DataContext, owner) &&
            IsCurrentResultActionGrid(grid, runspace) && owner.IsResultCollectionCurrent(context);

        void OnContextChange(object? sender, PropertyChangedEventArgs args)
        {
            if (!owner.IsResultCollectionViewCurrent(context) || runspace.IsBusy || runspace.IsDebuggerStopped)
                lifetime.Cancel();
        }

        void OnNodeChange(object? sender, PropertyChangedEventArgs args)
        {
            if (!applying && args.PropertyName == nameof(HierarchicalResultNodeViewModel.RawValue) && !IsCurrent())
                lifetime.Cancel();
        }

        void Retire(object? sender, EventArgs args) => lifetime.Cancel();
    }
}
