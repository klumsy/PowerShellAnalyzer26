using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    public IReadOnlyList<DebuggerVariableViewModel> DebuggerLocals { get; private set; } = [];
    public ObservableCollection<DebuggerVariableViewModel> DebuggerLocalRows { get; } = [];
    internal bool IsApplyingDebuggerLocalProjection { get; private set; }
    private bool _hasDebuggerLocalFilter;

    private string? _debuggerLocalFilter = string.Empty;
    public string? DebuggerLocalFilter
    {
        get => _debuggerLocalFilter;
        set
        {
            if (SetProperty(ref _debuggerLocalFilter, value))
            {
                ApplyDebuggerLocalFilter();
            }
        }
    }

    private bool _showChangedDebuggerLocals;
    public bool ShowChangedDebuggerLocals
    {
        get => _showChangedDebuggerLocals;
        set
        {
            if (SetProperty(ref _showChangedDebuggerLocals, value))
            {
                ApplyDebuggerLocalFilter();
            }
        }
    }

    public string DebuggerLocalsSummary => IsDebuggerStopped && _hasDebuggerLocalFilter
        ? $"{DebuggerLocalRows.Count} of {DebuggerLocals.Count}"
        : $"{DebuggerLocals.Count} local{(DebuggerLocals.Count == 1 ? string.Empty : "s")}";

    public bool HasNoMatchingDebuggerLocals => IsDebuggerStopped && _hasDebuggerLocalFilter && DebuggerLocalRows.Count == 0;

    internal void ReplaceDebuggerLocals(IReadOnlyList<DebugVariableInfo> locals)
    {
        DebuggerLocals = locals.Select(static local => new DebuggerVariableViewModel(local)).ToArray();
        ApplyDebuggerLocalFilter();
        OnPropertyChanged(nameof(DebuggerLocals));
    }

    internal void RestoreDebuggerLocalSelection(string name)
    {
        IsApplyingDebuggerLocalProjection = true;
        try
        {
            SelectedDebuggerLocal = DebuggerLocalRows.FirstOrDefault(local => local.Name == name);
        }
        finally
        {
            IsApplyingDebuggerLocalProjection = false;
        }
    }

    private void ApplyDebuggerLocalFilter()
    {
        var selected = SelectedDebuggerLocal;
        var term = DebuggerLocalFilter?.Trim().TrimStart('$') ?? string.Empty;
        var changedOnly = ShowChangedDebuggerLocals;
        _hasDebuggerLocalFilter = term.Length > 0 || changedOnly;
        var visible = !_hasDebuggerLocalFilter ? DebuggerLocals : DebuggerLocals.Where(row =>
            (!changedOnly || row.HasChange) &&
            (term.Length == 0 || row.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.TypeName.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();

        // Filtering must not select a different variable and retarget Properties.
        if (!visible.SequenceEqual(DebuggerLocalRows))
        {
            IsApplyingDebuggerLocalProjection = true;
            try
            {
                var matches = visible.ToHashSet();
                for (var index = DebuggerLocalRows.Count - 1; index >= 0; index--)
                {
                    if (!matches.Contains(DebuggerLocalRows[index]))
                    {
                        DebuggerLocalRows.RemoveAt(index);
                    }
                }

                for (var index = 0; index < visible.Count; index++)
                {
                    if (index >= DebuggerLocalRows.Count || !ReferenceEquals(DebuggerLocalRows[index], visible[index]))
                    {
                        DebuggerLocalRows.Insert(index, visible[index]);
                    }
                }

                SelectedDebuggerLocal = selected is not null && visible.Contains(selected) ? selected : null;
            }
            finally
            {
                IsApplyingDebuggerLocalProjection = false;
            }
        }

        NotifyDebuggerLocalRowsChanged();
    }

    private void NotifyDebuggerLocalRowsChanged()
    {
        OnPropertyChanged(nameof(DebuggerLocalsSummary));
        OnPropertyChanged(nameof(HasNoMatchingDebuggerLocals));
    }
}
