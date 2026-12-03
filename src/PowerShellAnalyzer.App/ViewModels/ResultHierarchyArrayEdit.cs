using System.Globalization;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

internal interface IResultHierarchyCollectionEdit
{
    object Owner { get; }
    string Member { get; }
    void Apply(HierarchicalResultNodeViewModel node);
}

internal sealed class ResultHierarchyArrayEdit : IResultHierarchyCollectionEdit
{
    private readonly object _previous;
    private readonly Array _replacement;
    private readonly ConfirmedHierarchyItem[] _items;
    private readonly string _tablePreview;

    public ResultHierarchyArrayEdit(object owner, string member, object previous, Array replacement, IReadOnlyList<object?> values)
    {
        Owner = owner;
        Member = member;
        _previous = previous;
        _replacement = replacement;
        _tablePreview = ResultTableProjectionService.DescribeConfirmedArrayItems(values);
        _items = values.Select(static (value, index) => ConfirmedHierarchyItem.Capture(
            index.ToString(CultureInfo.InvariantCulture), value, ResultHierarchyRowShape.Sequence))
            .ToArray();
    }

    public object Owner { get; }
    public string Member { get; }

    public ResultTableProjection ApplyToTable(ResultTableProjection table) =>
        ResultTableProjectionService.ReplaceCapturedArrayPreview(table, Owner, Member, _previous, _replacement, _tablePreview);

    public void Apply(HierarchicalResultNodeViewModel node)
    {
        if (node.IsCapturedArrayNote && node.Name == Member && ReferenceEquals(node.RawValue, _previous))
        {
            node.RebindCapturedCollection(_replacement, _items);
            node.RefreshContents(ResultHierarchyProjection.DescribeCount(_items.Length));
        }
    }
}

internal readonly record struct ConfirmedHierarchyItem(string Name, string TypeName, string Contents, object? Value,
    ResultHierarchyRowShape Shape = ResultHierarchyRowShape.Sequence)
{
    public static ConfirmedHierarchyItem Capture(string name, object? value, ResultHierarchyRowShape shape)
    {
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        return new(name, raw?.GetType().Name ?? "null", ResultTableProjectionService.DescribeConfirmedItem(value), value, shape);
    }

    public HierarchicalResultNodeViewModel CreateNode() =>
        ResultHierarchyProjection.ProjectConfirmedSlot(Name, TypeName, Contents, Value, Shape);

    public bool CanReuseValue(object? previous) => ReferenceEquals(previous, Value) ||
        (previous is null || ResultHierarchyProjection.GetScalarType(previous) is not null) &&
        (Value is null || ResultHierarchyProjection.GetScalarType(Value) is not null);
}
