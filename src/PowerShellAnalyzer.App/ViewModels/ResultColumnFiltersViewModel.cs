using System.Collections.Frozen;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultColumnFiltersViewModel : ViewModelBase
{
    private static readonly ModeChoice ValuesMode = new(null, "Checked values");
    private static readonly ModeChoice NumberMode = new(ResultRangeKind.Number, "Number range");
    private static readonly ModeChoice DateMode = new(ResultRangeKind.Date, "Date range");
    private readonly Dictionary<string, ResultColumnPredicate> _original;
    private readonly Dictionary<string, ResultColumnPredicate> _draft;
    private readonly Dictionary<string, RangeEdit> _rangeEdits = new(StringComparer.Ordinal);
    private Column? _selectedColumn;
    private ResultColumnFacet? _facet;
    private Choice[] _values = [];
    private ModeChoice[] _modes = [ValuesMode];
    private ModeChoice _selectedMode = ValuesMode;
    private string _lower = string.Empty;
    private string _upper = string.Empty;
    private string _rangeError = string.Empty;
    private string _search = string.Empty;
    private string _notice = string.Empty;
    private bool _ready;
    private bool _isApplying;

    internal ResultColumnFiltersViewModel(IEnumerable<string> columns, IReadOnlyList<ResultColumnPredicate> filters)
    {
        _original = filters.ToDictionary(item => item.Column, StringComparer.Ordinal);
        _draft = new(_original, StringComparer.Ordinal);
        foreach (var rule in filters)
        {
            if (rule.Range is { } range) _rangeEdits.Add(rule.Column, new(ModeFor(range.Kind), range.Lower, range.Upper, ""));
        }
        var captured = columns.Distinct(StringComparer.Ordinal).ToArray();
        Columns = [.. captured.Select(key => new Column(key, _draft.ContainsKey(key))),
            .. _draft.Keys.Where(key => !captured.Contains(key, StringComparer.Ordinal)).Select(key => new Column(key, true, isMissing: true))];
        SelectedColumn = Columns.FirstOrDefault(column => column.IsFiltered) ?? Columns.FirstOrDefault();
    }

    public IReadOnlyList<Column> Columns { get; }
    public Column? SelectedColumn
    {
        get => _selectedColumn;
        set
        {
            if (ReferenceEquals(_selectedColumn, value)) return;
            _ready = false;
            _facet = null;
            _values = [];
            Search = string.Empty;
            var range = value is not null ? _rangeEdits.GetValueOrDefault(value.Key) : null;
            _selectedMode = range?.Mode ?? ValuesMode;
            ReplaceModes();
            SetRangeText(range?.Lower ?? "", range?.Upper ?? "", range?.Error ?? "");
            SetProperty(ref _selectedColumn, value);
            NotifySelection();
            NotifyValues();
        }
    }
    public IReadOnlyList<ModeChoice> Modes => _modes;
    public ModeChoice? SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (value is null || !CanChangeMode || ReferenceEquals(_selectedMode, value) || !_modes.Contains(value) ||
                SelectedColumn is not { } column) return;
            _selectedMode = value;
            OnPropertyChanged();
            ResetColumnDraft(column);
        }
    }
    public bool IsValuesMode => ReferenceEquals(_selectedMode, ValuesMode);
    public bool IsRangeMode => !IsValuesMode;
    public bool IsDateMode => ReferenceEquals(_selectedMode, DateMode);
    public bool CanChangeMode => _facet is not null && !IsApplying;
    public bool CanEditRange => CanChangeMode && IsRangeMode;
    public string LowerBound
    {
        get => _lower;
        set { if (CanEditRange && SetProperty(ref _lower, value ?? "")) SaveRange(); }
    }
    public string UpperBound
    {
        get => _upper;
        set { if (CanEditRange && SetProperty(ref _upper, value ?? "")) SaveRange(); }
    }
    public string RangeError => _rangeError;
    public bool HasRangeError => _rangeError.Length != 0;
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
    public bool CanSelectValues => IsValuesMode && _ready && !IsApplying;
    public bool CanBulkToggle => CanSelectValues && VisibleValues.Length > 0;
    public bool CanResetColumn => !IsApplying && SelectedColumn is { } column && (column.IsFiltered || column.HasRangeError);
    public bool CanApply => !IsApplying && !_rangeEdits.Values.Any(edit => edit.Error.Length != 0) && (_draft.Count != _original.Count ||
        _draft.Values.Any(rule => !_original.TryGetValue(rule.Column, out var original) || !rule.EquivalentTo(original)));
    public string ActiveLabel => _draft.Count == 1 ? "1 column filtered" : $"{_draft.Count} columns filtered";
    public string CountLabel => _ready ? $"{_values.Count(value => value.IsChecked):N0} of {_values.Length:N0} selected" : string.Empty;

    internal void SetFacet(Column column, ResultColumnFacet facet)
    {
        if (!ReferenceEquals(SelectedColumn, column)) return;
        _facet = facet;
        _ready = facet.IsComplete;
        _draft.TryGetValue(column.Key, out var rule);
        _values = facet.Values.Select(value => new Choice(value, rule?.IncludesChoice(value.Key) ?? true, OnChoiceChanged)).ToArray();
        ReplaceModes();
        UpdateNotice();
        NotifySelection();
        NotifyValues();
    }

    internal void ResetColumn()
    {
        if (!CanResetColumn || SelectedColumn is not { } column) return;
        ResetColumnDraft(column);
    }

    private void ResetColumnDraft(Column column)
    {
        _draft.Remove(column.Key);
        _rangeEdits.Remove(column.Key);
        column.IsFiltered = false;
        column.HasRangeError = false;
        SetRangeText("", "", "");
        foreach (var choice in _values) choice.SetChecked(true);
        UpdateNotice();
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

    private static ModeChoice ModeFor(ResultRangeKind kind) => kind == ResultRangeKind.Date ? DateMode : NumberMode;

    private void ReplaceModes()
    {
        List<ModeChoice> available = [ValuesMode];
        if (_facet?.HasNumbers == true || ReferenceEquals(_selectedMode, NumberMode)) available.Add(NumberMode);
        if (_facet?.HasDates == true || ReferenceEquals(_selectedMode, DateMode)) available.Add(DateMode);
        _modes = available.ToArray();
        OnPropertyChanged(nameof(Modes));
        OnPropertyChanged(nameof(SelectedMode));
    }

    private void SaveRange()
    {
        if (SelectedColumn is not { } column || _selectedMode.Kind is not { } kind) return;
        var (range, error) = ResultColumnRange.Parse(kind, _lower, _upper);
        _rangeEdits[column.Key] = new(_selectedMode, _lower, _upper, error);
        var excluded = _draft.GetValueOrDefault(column.Key)?.Excluded ?? FrozenSet<ResultFacetKey>.Empty;
        if (range is null && excluded.Count == 0) _draft.Remove(column.Key);
        else _draft[column.Key] = new(column.Key, range, excluded);
        column.IsFiltered = _draft.ContainsKey(column.Key);
        column.HasRangeError = error.Length != 0;
        SetRangeText(_lower, _upper, error);
        UpdateNotice();
        NotifySelection();
    }

    private void SetRangeText(string lower, string upper, string error)
    {
        SetProperty(ref _lower, lower, nameof(LowerBound));
        SetProperty(ref _upper, upper, nameof(UpperBound));
        if (SetProperty(ref _rangeError, error, nameof(RangeError))) OnPropertyChanged(nameof(HasRangeError));
    }

    internal void UpdateNotice()
    {
        if (SelectedColumn is { IsMissing: true })
        {
            Notice = "This column was not captured in the current run. You can reset its rule without changing other filters.";
            return;
        }
        var rule = SelectedColumn is { } column ? _draft.GetValueOrDefault(column.Key) : null;
        var excluded = rule?.Excluded.Count ?? 0;
        Notice = IsRangeMode
            ? excluded > 0 ? $"{excluded:N0} exact value{(excluded == 1 ? "" : "s")} excluded in addition to the range rule." : "Only captured values of the selected kind can match a range."
            : _ready ? "Counts are from the capture, before filters."
            : rule?.Allowed is { } kept ? $"{kept.Count:N0} exact value{(kept.Count == 1 ? "" : "s")} kept. Reset column clears this rule."
            : excluded > 0 ? $"{excluded:N0} exact value{(excluded == 1 ? "" : "s")} excluded. Reset column clears this rule."
            : $"More than {ResultColumnFacet.DistinctLimit:N0} distinct values. Filter a grid cell directly or use a range.";
    }

    private void OnChoiceChanged(Choice choice)
    {
        if (CanSelectValues && _values.Contains(choice)) SaveChoices();
    }

    private void SaveChoices()
    {
        if (SelectedColumn is not { } column) return;
        if (_draft.GetValueOrDefault(column.Key) is { Allowed: null, Range: null, Excluded.Count: > 0 } previous)
        {
            // Editing exclusions in a checklist must not turn the rule into a closed list of the current values.
            var observed = _values.Select(value => value.Key).ToHashSet();
            var excluded = previous.Excluded.Where(key => !observed.Contains(key))
                .Concat(_values.Where(value => !value.IsChecked).Select(value => value.Key)).ToFrozenSet();
            if (excluded.Count == 0) _draft.Remove(column.Key);
            else _draft[column.Key] = new(column.Key, range: null, excluded);
        }
        else
        {
            var allowed = _values.Where(value => value.IsChecked).Select(value => value.Key).ToFrozenSet();
            if (allowed.Count == _values.Length) _draft.Remove(column.Key);
            else _draft[column.Key] = new(column.Key, allowed);
        }
        column.IsFiltered = _draft.ContainsKey(column.Key);
        UpdateNotice();
        NotifySelection();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(IsValuesMode));
        OnPropertyChanged(nameof(IsRangeMode));
        OnPropertyChanged(nameof(IsDateMode));
        OnPropertyChanged(nameof(CanChangeMode));
        OnPropertyChanged(nameof(CanEditRange));
        OnPropertyChanged(nameof(CanSelectValues));
        OnPropertyChanged(nameof(CanBulkToggle));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanResetColumn));
        OnPropertyChanged(nameof(ActiveLabel));
        OnPropertyChanged(nameof(CountLabel));
    }

    private sealed record RangeEdit(ModeChoice Mode, string Lower, string Upper, string Error);

    public sealed class ModeChoice
    {
        internal ModeChoice(ResultRangeKind? kind, string label) => (Kind, Label) = (kind, label);
        internal ResultRangeKind? Kind { get; }
        public string Label { get; }
    }

    private void NotifyValues()
    {
        OnPropertyChanged(nameof(VisibleValues));
        OnPropertyChanged(nameof(CanBulkToggle));
    }

    public sealed class Column : ViewModelBase
    {
        private bool _isFiltered;
        private bool _hasRangeError;
        internal Column(string key, bool isFiltered, bool isMissing = false) => (Key, _isFiltered, IsMissing) = (key, isFiltered, isMissing);
        internal string Key { get; }
        internal bool IsMissing { get; }
        public string Label => IsMissing ? $"{ResultTableColumn.Label(Key)} (not captured)" : ResultTableColumn.Label(Key);
        public bool IsFiltered { get => _isFiltered; internal set => SetProperty(ref _isFiltered, value); }
        public bool HasRangeError { get => _hasRangeError; internal set => SetProperty(ref _hasRangeError, value); }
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
