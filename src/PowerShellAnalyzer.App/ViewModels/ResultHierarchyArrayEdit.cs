using System.Globalization;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class ResultHierarchyArrayEdit
{
    private readonly object _previous;
    private readonly Array _replacement;
    private readonly ResultHierarchyArrayItem[] _items;
    private readonly string _tablePreview;

    public ResultHierarchyArrayEdit(object owner, string member, object previous, Array replacement, IReadOnlyList<object?> values)
    {
        Owner = owner;
        Member = member;
        _previous = previous;
        _replacement = replacement;
        _tablePreview = ResultTableProjectionService.DescribeConfirmedArrayItems(values);
        _items = values.Select(static (value, index) => new ResultHierarchyArrayItem(
            index.ToString(CultureInfo.InvariantCulture), value?.GetType().Name ?? "null", value?.ToString() ?? "<null>", value))
            .ToArray();
    }

    public object Owner { get; }
    public string Member { get; }

    public ResultTableProjection ApplyToTable(ResultTableProjection table) =>
        ResultTableProjectionService.ReplaceCapturedArrayPreview(table, Owner, Member, _previous, _replacement, _tablePreview);

    public void Apply(HierarchicalResultNodeViewModel node)
    {
        if (node.IsCapturedArrayNote && node.Name == Member && ReferenceEquals(node.RawValue, _previous) &&
            (node.Children.Count == _items.Length || node.Children.Count == 1 && node.Children[0].IsPlaceholder))
        {
            node.RebindCapturedArray(_replacement, _items);
        }
    }
}

internal readonly record struct ResultHierarchyArrayItem(string Index, string TypeName, string Contents, object? Value)
{
    public HierarchicalResultNodeViewModel CreateNode() => new(Index, TypeName, Contents, Value);
}
