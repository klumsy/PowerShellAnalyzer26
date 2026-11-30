using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private static readonly ResultSortCriterion DefaultResultSort = new(ResultTableColumn.OutputClassKey);
    private ResultSortCriterion[] _preferredResultSort = [DefaultResultSort];
    private ResultSortCriterion[] _activeResultSort = [DefaultResultSort];
    private bool _updatingSortColumns;

    internal IReadOnlyList<ResultSortCriterion> ActiveResultSort => _activeResultSort;

    public string SelectedResultSortColumn
    {
        get => _activeResultSort[0].Column;
        set
        {
            if (!_updatingSortColumns && value != SelectedResultSortColumn && ResultSortColumns.Contains(value))
            {
                SetResultSort([new(value, IsResultSortDescending)]);
            }
        }
    }

    public bool IsResultSortDescending
    {
        get => _activeResultSort[0].Descending;
        set
        {
            if (!_updatingSortColumns && value != IsResultSortDescending)
            {
                SetResultSort([_activeResultSort[0] with { Descending = value }, .. _activeResultSort.Skip(1)]);
            }
        }
    }

    internal void SetResultSort(IEnumerable<ResultSortCriterion> criteria)
    {
        var columns = ResultSortColumns.ToHashSet(StringComparer.Ordinal);
        var next = criteria.Where(key => columns.Contains(key.Column))
            .DistinctBy(key => key.Column, StringComparer.Ordinal).ToArray();
        if (next.Length == 0)
        {
            return;
        }

        _preferredResultSort = next;
        UpdateActiveResultSort();
    }

    internal void AddOrReverseResultSort(string column)
    {
        if (!ResultSortColumns.Contains(column))
        {
            return;
        }

        var keys = _activeResultSort.ToList();
        var index = keys.FindIndex(key => key.Column == column);
        if (index >= 0)
        {
            keys[index] = keys[index] with { Descending = !keys[index].Descending };
            SetResultSort(keys);
        }
        else
        {
            SetResultSort([.. keys, new(column)]);
        }
    }

    internal void UpdateResultSortColumns(IReadOnlyList<string> columns)
    {
        if (ResultSortColumns.SequenceEqual(columns, StringComparer.Ordinal))
        {
            return;
        }

        _updatingSortColumns = true;
        try
        {
            var prefix = 0;
            while (prefix < ResultSortColumns.Count && prefix < columns.Count && ResultSortColumns[prefix] == columns[prefix])
            {
                prefix++;
            }
            while (ResultSortColumns.Count > prefix)
            {
                ResultSortColumns.RemoveAt(ResultSortColumns.Count - 1);
            }
            for (var i = prefix; i < columns.Count; i++)
            {
                ResultSortColumns.Add(columns[i]);
            }

            // Partial output (and unrelated schemas) must not erase a user's sort preferences.
            UpdateActiveResultSort();
        }
        finally
        {
            _updatingSortColumns = false;
        }
    }

    private void UpdateActiveResultSort()
    {
        var active = _preferredResultSort.Where(key => ResultSortColumns.Contains(key.Column)).ToArray();
        if (active.Length == 0)
        {
            active = [new(ResultSortColumns.FirstOrDefault() ?? DefaultResultSort.Column)];
        }
        if (_activeResultSort.SequenceEqual(active))
        {
            return;
        }

        var previous = _activeResultSort[0];
        _activeResultSort = active;
        OnPropertyChanged(nameof(ActiveResultSort));
        if (previous.Column != active[0].Column)
        {
            OnPropertyChanged(nameof(SelectedResultSortColumn));
        }
        if (previous.Descending != active[0].Descending)
        {
            OnPropertyChanged(nameof(IsResultSortDescending));
        }
    }

}
