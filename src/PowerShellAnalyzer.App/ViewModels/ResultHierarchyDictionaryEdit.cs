namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class ResultHierarchyDictionaryEdit(object owner, string member, object previous, object replacement,
    IReadOnlyList<string> keys, IReadOnlyList<object?> values) : IResultHierarchyCollectionEdit
{
    public object Owner { get; } = owner;
    public string Member { get; } = member;

    private readonly ConfirmedHierarchyItem[] _items = values.Select((value, index) =>
        new ConfirmedHierarchyItem(keys[index], value?.GetType().Name ?? "null", value?.ToString() ?? "<null>",
            value, ResultHierarchyRowShape.Dictionary)).ToArray();

    public void Apply(HierarchicalResultNodeViewModel node)
    {
        if (node.IsCapturedDictionaryNote && node.Name == Member && ReferenceEquals(node.RawValue, previous))
        {
            node.RebindCapturedCollection(replacement, _items);
            node.RefreshContents(ResultHierarchyProjection.DescribeCount(_items.Length));
        }
    }
}
