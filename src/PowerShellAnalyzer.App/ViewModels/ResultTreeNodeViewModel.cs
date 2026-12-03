using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultTreeNodeViewModel : ViewModelBase
{
    public ResultTreeNodeViewModel(
        string label,
        ResultTableRow? row = null,
        string? groupKey = null,
        IEnumerable<ResultTreeNodeViewModel>? children = null,
        string? displayLabel = null)
    {
        Label = label;
        DisplayLabel = displayLabel ?? label;
        Row = row;
        GroupKey = groupKey ?? label;
        IsGroup = row is null;
        Children = children as ResultTreeNodeViewModel[] ?? children?.ToArray() ?? [];
    }

    public string Label { get; }

    private string DisplayLabel { get; }

    public ResultTableRow? Row { get; }

    private bool _isMarked;
    public bool IsMarked
    {
        get => _isMarked;
        internal set => SetProperty(ref _isMarked, value);
    }

    public string GroupKey { get; }

    public bool IsGroup { get; }
    public int? GroupItemCount => Group?.Count;
    public string? GroupItemCountLabel => Group?.ItemCountLabel;
    internal string? GroupMeasureColumn { get; init; }
    internal string? GroupMeasureText { get; init; }

    internal ResultGroupPath? GroupPath { get; init; }
    internal ResultGroupViewModel? Group { get; init; }
    internal bool IsGroupExpanded { get; set; }

    public IReadOnlyList<ResultTreeNodeViewModel> Children { get; }

    public string GetCell(string columnName, string firstColumnName)
    {
        if (Row is null)
        {
            return string.Equals(columnName, firstColumnName, StringComparison.Ordinal)
                ? DisplayLabel
                : columnName == GroupMeasureColumn ? GroupMeasureText ?? string.Empty : string.Empty;
        }

        return Row[columnName];
    }
}

// Display text alone cannot distinguish a subgroup under two parents or a missing value from a literal caption.
internal sealed record ResultGroupPath(ResultGroupPath? Parent, string Column, ResultGroupingKey Value);
