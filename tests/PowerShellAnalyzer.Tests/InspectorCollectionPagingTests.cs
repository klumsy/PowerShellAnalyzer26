using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCollectionPagingTests
{
    private const int PageSize = 20;
    private readonly ObjectInspectionService _service = new();

    [Fact]
    public void OrderedDictionaryPagesKeepInsertionOrderAndAbsoluteKeyPaths()
    {
        var dictionary = new OrderedDictionary();
        var expected = new Row[58];
        for (var index = 0; index < expected.Length; index++)
        {
            var number = expected.Length - index;
            var value = $"value-{index:D2}";
            if (index % 2 == 0)
            {
                dictionary.Add(number, value);
                expected[index] = new($"$[key#{index}]", $"{number}", value);
            }
            else
            {
                var key = $"key'{number:D2}";
                dictionary.Add(key, value);
                expected[index] = new($"$['key''{number:D2}']", key, value);
            }
        }

        AssertPages(InspectRoot(dictionary), expected);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(58)]
    public void ClrArrayPagesKeepAbsoluteIndicesAndStopAtTheEnd(int count)
    {
        var values = Enumerable.Range(0, count).Select(index => $"item-{count - index:D2}").ToArray();
        var expected = values.Select((value, index) => new Row($"$[{index}]", $"[{index}]", value)).ToArray();

        AssertPages(InspectRoot(values), expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactFrameworkListsPagePassivelyAndRejectSameLengthMutations(bool arrayList)
    {
        var values = Enumerable.Range(0, 58).Select(index => $"item-{index:D2}").ToList();
        IList list = arrayList ? new ArrayList(values) : values;
        var first = InspectRoot(list, evaluateDeferred: false);
        Assert.NotNull(first.CollectionContinuation);
        AssertPages(first, values.Select((value, index) => new Row($"$[{index}]", $"[{index}]", value)).ToArray());
        var second = InspectRoot(list, evaluateDeferred: false);
        var cursor = RequireContinuation(second.CollectionContinuation);
        list[21] = "changed";
        var stale = ReadNext(cursor);
        Assert.Empty(stale.Items);
        Assert.Null(stale.Continuation);
        Assert.Contains("changed", stale.Notice);
        Assert.Equal("item-00", second.Children[0].DisplayValue);
    }

    [Fact]
    public void NestedArrayContinuationRetainsItsPathAndAncestorCycle()
    {
        var items = Enumerable.Repeat<object>("item", 41).ToArray();
        items[20] = items;
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Nested.items", items));

        var nested = Assert.Single(InspectRoot(target).Children);
        Assert.Equal("$.'Nested.items'", nested.CapturedPath);
        var expected = Enumerable.Range(0, items.Length).Select(index =>
            new Row($"$.'Nested.items'[{index}]", $"[{index}]", index == 20 ? "<cycle>" : "item")).ToArray();
        AssertPages(nested, expected);

        var cycle = ReadNext(RequireContinuation(GetContinuation(nested))).Items[0];
        Assert.Empty(cycle.Children);
        Assert.Null(GetContinuation(cycle));
    }

    [Fact]
    public void DictionaryMutationWithUnchangedCountInvalidatesOnlyTheUnreadPage()
    {
        var dictionary = new OrderedDictionary();
        for (var index = 0; index < 58; index++)
        {
            dictionary.Add($"key-{index}", $"value-{index}");
        }

        var root = InspectRoot(dictionary);
        var secondCursor = RequireContinuation(GetContinuation(root));
        var second = ReadNext(secondCursor);
        Assert.Null(second.Notice);
        AssertRows(Enumerable.Range(20, 20).Select(index =>
            new Row($"$['key-{index}']", $"key-{index}", $"value-{index}")), second.Items);
        var thirdCursor = RequireContinuation(second.Continuation);

        dictionary.Remove("key-0");
        dictionary.Add("replacement", "new value");
        Assert.Equal(58, dictionary.Count);

        var stale = ReadNext(thirdCursor);
        Assert.Empty(stale.Items);
        Assert.Null(stale.Continuation);
        Assert.False(string.IsNullOrWhiteSpace(stale.Notice));
        Assert.Matches(@"(?i)\b(?:chang\w*|modif\w*|stale|version|invalidat\w*)\b", stale.Notice);
        AssertReplay(thirdCursor, stale);
        AssertReplay(secondCursor, second);
        Assert.Equal("$['key-0']", root.Children[0].CapturedPath);
    }

    [Fact]
    public void ReadingLateItemsDoesNotRepeatTheParentGetterOrEvaluateItems()
    {
        var late = new GetterProbe();
        var enumerable = new EnumerableProbe();
        var items = Enumerable.Repeat<object>("item", 22).ToArray();
        items[20] = late;
        items[21] = enumerable;
        var target = new CollectionOwner(items);

        var collection = Assert.Single(InspectRoot(target).Children, node => node.Name == nameof(CollectionOwner.Items));
        Assert.Equal(1, target.GetterCalls);
        Assert.Equal(0, late.Calls);
        Assert.Equal(0, enumerable.Calls);

        var cursor = RequireContinuation(GetContinuation(collection));
        var page = ReadNext(cursor);
        Assert.Equal(new[] { "$.Items[20]", "$.Items[21]" }, page.Items.Select(node => node.CapturedPath));
        Assert.Null(page.Notice);
        Assert.Null(page.Continuation);
        Assert.Null(GetContinuation(page.Items[1]));
        AssertReplay(cursor, page);
        Assert.Equal(1, target.GetterCalls);
        Assert.Equal(0, late.Calls);
        Assert.Equal(0, enumerable.Calls);
    }

    [Fact]
    public void OnlyLiveCollectionPagesRetainDrillIdentityWithoutEditOrStoreAuthority()
    {
        var probe = new GetterProbe();
        var credential = new PSCredential("relay", new System.Security.SecureString());
        object[] input = ["first", probe, credential];
        var live = Assert.Single(_service.Inspect(input, maxChildren: 1).Tree);
        var second = ReadNext(RequireContinuation(live.CollectionContinuation));
        var drill = Assert.Single(second.Items);
        Assert.Same(probe, drill.CollectionDrillValue?.Value);
        Assert.Null(drill.CapturedValue);
        Assert.False(drill.CanEditNestedNote);
        Assert.False(drill.CanEditNestedCollection);
        Assert.Null(Assert.Single(ReadNext(RequireContinuation(second.Continuation)).Items).CollectionDrillValue);
        Assert.Equal(0, probe.Calls);

        var preview = Assert.Single(_service.Inspect(input, previewOnly: true, maxChildren: 1).Tree);
        var page = ReadNext(RequireContinuation(preview.CollectionContinuation));
        Assert.Null(Assert.Single(page.Items).CollectionDrillValue);
        Assert.Equal(0, probe.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UntrustedEnumerableAndDerivedDictionaryNeverOfferContinuation(bool evaluateDeferred)
    {
        var enumerable = new EnumerableProbe();
        var derived = new DerivedDictionary();
        for (var index = 0; index < 58; index++)
        {
            derived.Add($"key-{index}", index);
        }

        var sequenceRoot = InspectRoot(enumerable, evaluateDeferred);
        var dictionaryRoot = InspectRoot(derived, evaluateDeferred);
        if (evaluateDeferred)
        {
            AssertPreviewLimit(sequenceRoot);
            AssertPreviewLimit(dictionaryRoot);
        }
        else
        {
            Assert.Equal(0, enumerable.Calls);
            Assert.Equal(0, derived.EnumerationCalls);
        }

        Assert.Null(GetContinuation(sequenceRoot));
        Assert.Null(GetContinuation(dictionaryRoot));

        static void AssertPreviewLimit(ObjectInspectionNode root)
        {
            Assert.Equal(PageSize, root.Children.Count(node => node.CapturedPath is not null));
            var notice = Assert.Single(root.Children, node => node.CapturedPath is null);
            Assert.Contains("Preview limited to 20 items", notice.DisplayValue);
            Assert.Same(notice, root.Children[^1]);
        }
    }

    private ObjectInspectionNode InspectRoot(object value, bool evaluateDeferred = true) =>
        Assert.Single(_service.Inspect(value, cancellationToken: TestContext.Current.CancellationToken,
            evaluateDeferred: evaluateDeferred).Tree);

    private static void AssertPages(ObjectInspectionNode root, Row[] expected)
    {
        AssertRows(expected[..PageSize], root.Children);
        var reads = new List<(IObjectInspectionCollectionContinuation Cursor, ObjectInspectionCollectionPage Page)>();
        var continuation = GetContinuation(root);
        foreach (var rows in expected.Skip(PageSize).Chunk(PageSize))
        {
            var cursor = RequireContinuation(continuation);
            var page = ReadNext(cursor);
            AssertRows(rows, page.Items);
            Assert.Null(page.Notice);
            reads.Add((cursor, page));
            continuation = page.Continuation;
        }

        Assert.Null(continuation);
        for (var index = 0; index < reads.Count; index++)
        {
            // Replay old cursors after advancing the chain, including each replay's next cursor.
            var replay = AssertReplay(reads[index].Cursor, reads[index].Page);
            if (index + 1 < reads.Count)
            {
                AssertReplay(RequireContinuation(replay.Continuation), reads[index + 1].Page);
            }
        }

        AssertRows(expected[..PageSize], root.Children);
    }

    private static void AssertRows(IEnumerable<Row> expected, IEnumerable<ObjectInspectionNode> items) =>
        Assert.Equal(expected, items.Select(node => new Row(node.CapturedPath, node.Name, node.DisplayValue)));

    private static ObjectInspectionCollectionPage AssertReplay(IObjectInspectionCollectionContinuation cursor,
        ObjectInspectionCollectionPage expected)
    {
        var replay = ReadNext(cursor);
        Assert.Same(expected, replay);
        return replay;
    }

    private static IObjectInspectionCollectionContinuation? GetContinuation(ObjectInspectionNode node) => node.CollectionContinuation;

    private static IObjectInspectionCollectionContinuation RequireContinuation(IObjectInspectionCollectionContinuation? continuation)
    {
        Assert.True(continuation is not null, "Expected CollectionContinuation for items beyond the current page.");
        return continuation;
    }

    private static ObjectInspectionCollectionPage ReadNext(IObjectInspectionCollectionContinuation cursor) => cursor.ReadNext();

    private sealed record Row(string? Path, string Name, string Value);

    private sealed class CollectionOwner(object[] values)
    {
        public int GetterCalls;

        public object[] Items
        {
            get
            {
                GetterCalls++;
                return values;
            }
        }
    }

    private sealed class GetterProbe
    {
        public int Calls;
        public int Reading => ++Calls;

        public override string ToString() => $"formatted-{++Calls}";
    }

    private sealed class EnumerableProbe : IEnumerable
    {
        public int Calls;

        public IEnumerator GetEnumerator()
        {
            Calls++;
            return Enumerable.Range(0, 58).GetEnumerator();
        }

        public override string ToString() => $"formatted-{++Calls}";
    }

    private sealed class DerivedDictionary : OrderedDictionary, IDictionary
    {
        public int EnumerationCalls;

        IDictionaryEnumerator IDictionary.GetEnumerator() => GetProbeEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetProbeEnumerator();

        private IDictionaryEnumerator GetProbeEnumerator()
        {
            EnumerationCalls++;
            return base.GetEnumerator();
        }
    }
}
