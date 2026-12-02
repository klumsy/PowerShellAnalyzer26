using System.Collections.Frozen;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultColumnFiltersViewModel : ViewModelBase
{
    private readonly Dictionary<string, ResultColumnPredicate> _original;
    private readonly Dictionary<string, ResultColumnPredicate> _draft;
    private Column? _selectedColumn;
    private Choice[] _values = [];
    private string _search = string.Empty;
    private string _notice = string.Empty;
    private bool _ready;
    private bool _isApplying;

    internal ResultColumnFiltersViewModel(IEnumerable<string> columns, IReadOnlyList<ResultColumnPredicate> filters)
    {
        _original = filters.ToDictionary(item => item.Column, StringComparer.Ordinal);
        _draft = new(_original, StringComparer.Ordinal);
        Columns = columns.Select(key => new Column(key, _draft.ContainsKey(key))).ToArray();
        _selectedColumn = Columns.FirstOrDefault(column => column.IsFiltered) ?? Columns.FirstOrDefault();
    }

    public IReadOnlyList<Column> Columns { get; }
    public Column? SelectedColumn
    {
        get => _selectedColumn;
        set
        {
            if (ReferenceEquals(_selectedColumn, value)) return;
            _ready = false;
            _values = [];
            Search = string.Empty;
            SetProperty(ref _selectedColumn, value);
            NotifySelection();
            NotifyValues();
        }
    }
    public Choice[] VisibleValues => _search.Length == 0 ? _values : _values.Where(value =>
        value.Display.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase) ||
        value.Kind.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value)) NotifyValues();
        }
    }
    public string Notice { get => _notice; internal set => SetProperty(ref _notice, value); }
    public bool IsApplying
    {
        get => _isApplying;
        internal set
        {
            if (SetProperty(ref _isApplying, value)) NotifySelection();
        }
    }
    public bool CanSelectValues => _ready && !IsApplying;
    public bool CanBulkToggle => CanSelectValues && VisibleValues.Length > 0;
    public bool CanResetColumn => !IsApplying && SelectedColumn?.IsFiltered == true;
    public bool CanApply => !IsApplying && (_draft.Count != _original.Count ||
        _draft.Values.Any(rule => !_original.TryGetValue(rule.Column, out var original) || !rule.Allowed.SetEquals(original.Allowed)));
    public string ActiveLabel => _draft.Count == 1 ? "1 column filtered" : $"{_draft.Count} columns filtered";
    public string CountLabel => _ready ? $"{_values.Count(value => value.IsChecked):N0} of {_values.Length:N0} selected" : string.Empty;

    internal void SetFacet(Column column, ResultColumnFacet facet)
    {
        if (!ReferenceEquals(SelectedColumn, column)) return;
        _ready = facet.IsComplete;
        _draft.TryGetValue(column.Key, out var rule);
        _values = facet.Values.Select(value => new Choice(value, rule?.Allowed.Contains(value.Key) ?? true, OnChoiceChanged)).ToArray();
        Notice = _ready ? "Counts are from the capture, before filters." :
            $"More than {ResultColumnFacet.DistinctLimit:N0} distinct values. Use the grouped text filter instead.";
        NotifySelection();
        NotifyValues();
    }

    internal void ResetColumn()
    {
        if (!CanResetColumn || SelectedColumn is not { } column) return;
        _draft.Remove(column.Key);
        column.IsFiltered = false;
        foreach (var choice in _values) choice.SetChecked(true);
        NotifySelection();
    }

    internal void ToggleShown(bool select)
    {
        if (!CanBulkToggle) return;
        foreach (var choice in VisibleValues) choice.SetChecked(select);
        SaveChoices();
    }

    internal void Toggle(Choice choice)
    {
        if (CanSelectValues && _values.Contains(choice)) choice.IsChecked = !choice.IsChecked;
    }

    internal ResultColumnPredicate[] Capture() => _draft.Values.ToArray();

    private void OnChoiceChanged(Choice choice)
    {
        if (CanSelectValues && _values.Contains(choice)) SaveChoices();
    }

    private void SaveChoices()
    {
        if (SelectedColumn is not { } column) return;
        var allowed = _values.Where(value => value.IsChecked).Select(value => value.Key).ToFrozenSet();
        if (allowed.Count == _values.Length) _draft.Remove(column.Key);
        else _draft[column.Key] = new(column.Key, allowed);
        column.IsFiltered = _draft.ContainsKey(column.Key);
        NotifySelection();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(CanSelectValues));
        OnPropertyChanged(nameof(CanBulkToggle));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanResetColumn));
        OnPropertyChanged(nameof(ActiveLabel));
        OnPropertyChanged(nameof(CountLabel));
    }

    private void NotifyValues()
    {
        OnPropertyChanged(nameof(VisibleValues));
        OnPropertyChanged(nameof(CanBulkToggle));
    }

    public sealed class Column : ViewModelBase
    {
        private bool _isFiltered;
        internal Column(string key, bool isFiltered) => (Key, _isFiltered) = (key, isFiltered);
        internal string Key { get; }
        public string Label => ResultTableColumn.Label(Key);
        public bool IsFiltered { get => _isFiltered; internal set => SetProperty(ref _isFiltered, value); }
    }

    public sealed class Choice : ViewModelBase
    {
        private readonly ResultColumnFacet.Value _value;
        private readonly Action<Choice> _changed;
        private bool _isChecked;
        internal Choice(ResultColumnFacet.Value value, bool isChecked, Action<Choice> changed) =>
            (_value, _isChecked, _changed) = (value, isChecked, changed);

        internal ResultFacetKey Key => _value.Key;
        public string Display => _value.Display;
        public string Kind => Key.Kind;
        public int Count => _value.Count;
        public bool IsChecked
        {
            get => _isChecked;
            set { if (SetChecked(value)) _changed(this); }
        }
        internal bool SetChecked(bool value) => SetProperty(ref _isChecked, value, nameof(IsChecked));
    }
}
