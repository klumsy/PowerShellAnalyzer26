using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    internal const int MaxResultGroupKeys = 4;
    private string[] _authoredResultGroupKeys = [TypeResultGrouping];
    private string[] _activeResultGroupKeys = [TypeResultGrouping];
    private bool _updatingResultGroupingOptions;
    private ResultGroupOrder? _groupOrder;

    internal ResultGroupOrder? GroupOrder
    {
        get => _groupOrder;
        set => SetProperty(ref _groupOrder, value);
    }

    internal ResultGroupOrder? EffectiveGroupOrder(IReadOnlyList<string> columns) => IsResultGroupingActive &&
        GroupOrder is { } order && (!order.UsesMeasure || order.Column is { } key && columns.Contains(key, StringComparer.Ordinal))
            ? order : null;

    internal IReadOnlyList<string> AuthoredResultGroupKeys => _authoredResultGroupKeys;
    internal IReadOnlyList<string> ActiveResultGroupKeys => _activeResultGroupKeys;

    public string SelectedResultGrouping
    {
        get => _activeResultGroupKeys.FirstOrDefault() ?? NoResultGrouping;
        set
        {
            if (_updatingResultGroupingOptions || value == SelectedResultGrouping || !ResultGroupingOptions.Contains(value))
            {
                return;
            }

            SetResultGroupingKeys(value == NoResultGrouping ? [] : [value, .. _authoredResultGroupKeys.Skip(1)]);
        }
    }

    public bool IsResultGroupingActive => _activeResultGroupKeys.Length > 0;

    internal static string ResultGroupColumnKey(string key) => key == TypeResultGrouping ? ResultTableColumn.OutputClassKey : key;

    internal void SetResultGroupingKeys(IEnumerable<string> keys)
    {
        var next = keys.Where(key => key != NoResultGrouping &&
                (_authoredResultGroupKeys.Contains(key) || ResultGroupingOptions.Contains(key)))
            .Distinct(StringComparer.Ordinal).Take(MaxResultGroupKeys).ToArray();
        if (_authoredResultGroupKeys.SequenceEqual(next, StringComparer.Ordinal))
        {
            return;
        }

        _authoredResultGroupKeys = next;
        UpdateActiveResultGroupKeys();
        OnPropertyChanged(nameof(AuthoredResultGroupKeys));
    }

    internal void UpdateResultGroupingOptions(IReadOnlyList<string> columns)
    {
        string[] options = [NoResultGrouping, TypeResultGrouping, .. columns.Where(column =>
            column != ResultTableColumn.OutputClassKey)];
        if (ResultGroupingOptions.SequenceEqual(options, StringComparer.Ordinal))
        {
            return;
        }

        _updatingResultGroupingOptions = true;
        try
        {
            var prefix = 0;
            while (prefix < ResultGroupingOptions.Count && prefix < options.Length && ResultGroupingOptions[prefix] == options[prefix])
            {
                prefix++;
            }
            while (ResultGroupingOptions.Count > prefix)
            {
                ResultGroupingOptions.RemoveAt(ResultGroupingOptions.Count - 1);
            }
            for (var i = prefix; i < options.Length; i++)
            {
                ResultGroupingOptions.Add(options[i]);
            }
            UpdateActiveResultGroupKeys();
            // A collection edit can temporarily clear the ComboBox even when the key still exists.
            OnPropertyChanged(nameof(SelectedResultGrouping));
        }
        finally
        {
            _updatingResultGroupingOptions = false;
        }
    }

    private void UpdateActiveResultGroupKeys()
    {
        var next = _authoredResultGroupKeys.Where(ResultGroupingOptions.Contains).ToArray();
        if (next.Length == 0 && _authoredResultGroupKeys.Length > 0)
        {
            next = [TypeResultGrouping];
        }
        if (_activeResultGroupKeys.SequenceEqual(next, StringComparer.Ordinal))
        {
            return;
        }

        var previous = SelectedResultGrouping;
        _activeResultGroupKeys = next;
        OnPropertyChanged(nameof(ActiveResultGroupKeys));
        if (previous != SelectedResultGrouping)
        {
            OnPropertyChanged(nameof(SelectedResultGrouping));
            OnPropertyChanged(nameof(IsResultGroupingActive));
        }
    }
}
