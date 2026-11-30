using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultHierarchyPagingTests
{
    [Fact]
    public void ArraysAndMetadataPageWithoutRenumberingOrProjectingBeyondThePage()
    {
        var values = Enumerable.Range(0, 52).Cast<object>().ToArray();
        var root = ResultHierarchyProjection.Project(0, values);
        var first = ReadBranch(root);
        Assert.Equal(25, first.Count);
        Assert.Equal("23", first[23].Name);
        var last = first[^1];
        var second = ReadPage(last);
        Assert.Equal("24", second[0].Name);
        Assert.Same(values[24], second[0].RawValue);
        Assert.Null(last.TakeNextPage());
        var third = ReadPage(second[^1]);
        Assert.Equal(["48", "49", "50", "51"], third.Select(node => node.Name));
        Assert.DoesNotContain(third, node => node.IsContinuation);

        var propertyBag = new PSObject();
        for (var index = 0; index < 28; index++)
        {
            propertyBag.Properties.Add(new PSNoteProperty($"Field{index:D2}", index));
        }
        var properties = ReadBranch(ResultHierarchyProjection.Project(0, propertyBag));
        var remaining = ReadPage(properties[^1]);
        Assert.Equal(["Field24", "Field25", "Field26", "Field27"], remaining.Select(node => node.Name));
        Assert.All(remaining, node => Assert.Equal(ResultHierarchyRowShape.Properties, node.Shape));
    }

    [Fact]
    public void UnknownEnumerableIsReadAndDisposedOnlyOnceWithoutOfferingAReplay()
    {
        var sequence = new OneShotSequence();
        var root = ResultHierarchyProjection.Project(0, sequence);
        Assert.Equal(0, sequence.Enumerations);

        var page = ReadBranch(root);
        Assert.Equal(1, sequence.Enumerations);
        Assert.Equal(25, sequence.Advances);
        Assert.Equal(1, sequence.Disposals);
        Assert.Equal("23", page[23].Name);
        Assert.True(page[^1].IsPlaceholder);
        Assert.Contains("Preview limited", page[^1].Contents);
        Assert.Null(page[^1].TakeNextPage());
        Assert.Null(root.TakeLoader());
    }

    [Fact]
    public void MutationDuringVersionedListPagingStopsInsteadOfReplaying()
    {
        var list = Enumerable.Range(0, 50).ToList();
        var page = ReadBranch(ResultHierarchyProjection.Project(0, list));
        list.Insert(0, -1);
        var remainder = ReadPage(page[^1]);
        var notice = Assert.Single(remainder);
        Assert.True(notice.IsPlaceholder);
        Assert.StartsWith("<error:", notice.Contents);
    }

    [Fact]
    public void DeepLazyExpansionStillDetectsAnAncestorCycle()
    {
        var map = new OrderedDictionary();
        var branch = map;
        for (var index = 0; index < 9; index++)
        {
            var child = new OrderedDictionary();
            branch["next"] = child;
            branch = child;
        }
        branch["again"] = map;

        var node = ResultHierarchyProjection.Project(0, map);
        for (var index = 0; index < 9; index++)
        {
            node = Assert.Single(ReadBranch(node));
            Assert.Equal("next", node.Name);
            Assert.True(node.HasChildren);
        }
        var cycle = Assert.Single(ReadBranch(node));
        Assert.Equal("<cycle>", cycle.Contents);
        Assert.Same(map, cycle.RawValue);
        Assert.False(cycle.HasChildren);
    }

    private static IReadOnlyList<HierarchicalResultNodeViewModel> ReadBranch(HierarchicalResultNodeViewModel node) =>
        node.TakeLoader()!(TestContext.Current.CancellationToken);

    private static IReadOnlyList<HierarchicalResultNodeViewModel> ReadPage(HierarchicalResultNodeViewModel node)
    {
        Assert.True(node.IsContinuation);
        return node.TakeNextPage()!(TestContext.Current.CancellationToken);
    }

    private sealed class OneShotSequence : IEnumerable
    {
        public int Enumerations { get; private set; }
        public int Advances { get; private set; }
        public int Disposals { get; private set; }

        public IEnumerator GetEnumerator()
        {
            Assert.Equal(1, ++Enumerations);
            return Read();
        }

        private IEnumerator Read()
        {
            try
            {
                for (var index = 0; index < 50; index++)
                {
                    Advances++;
                    yield return index;
                }
            }
            finally
            {
                Disposals++;
            }
        }
    }
}
