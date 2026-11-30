using Avalonia.Data.Converters;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    public static IMultiValueConverter ResultCellToolTip { get; } =
        new FuncMultiValueConverter<object?, string?>((IReadOnlyList<object?> values) => values switch
        {
            [string { Length: > 0 }, ResultTreeNodeViewModel { IsGroup: true } group] => group.Label,
            [string value, _] => value,
            _ => null
        });
}
