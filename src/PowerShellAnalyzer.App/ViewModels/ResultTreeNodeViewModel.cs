using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultTreeNodeViewModel : ViewModelBase
{
    public ResultTreeNodeViewModel(
        string label,
        ResultTableRow? row = null,
        string? groupKey = null,
        IEnumerable<ResultTreeNodeViewModel>? children = null)
    {
        Label = label;
        Row = row;
        GroupKey = groupKey ?? label;
        IsGroup = row is null;
        foreach (var child in children ?? Array.Empty<ResultTreeNodeViewModel>())
        {
            Children.Add(child);
        }
    }

    public string Label { get; }

    public ResultTableRow? Row { get; }

    public string GroupKey { get; }

    public bool IsGroup { get; }

    public ObservableCollection<ResultTreeNodeViewModel> Children { get; } = [];

    public string GetCell(string columnName, string firstColumnName)
    {
        if (Row is null)
        {
            return string.Equals(columnName, firstColumnName, StringComparison.Ordinal)
                ? Label
                : string.Empty;
        }

        return Row[columnName];
    }
}
