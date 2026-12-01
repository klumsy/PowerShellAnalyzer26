using System.Collections;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class AutomaticWatchExpressionTests
{
    [Theory]
    [InlineData("$a[0]", 12)]
    [InlineData("($a[-1])", 99)]
    [InlineData("$a[-2]", 12)]
    public void ReadsAnInBoundsIntegerLiteralFromARawOrWrappedArray(string expression, int expected)
    {
        foreach (var source in new object[] { new[] { 12, 99 }, PSObject.AsPSObject(new[] { 12, 99 }) })
        {
            var result = Read(expression, source);
            Assert.False(result.RequiresExplicitEvaluation);
            Assert.Equal(expected, Assert.Single(result.OutputObjects));
            Assert.Empty(result.Errors);
        }
    }

    [Fact]
    public void StoredTraversalKeepsMemberAndIndexOrder()
    {
        var item = new PSObject();
        item.Members.Add(new PSNoteProperty("Reading", new[] { 12, 34 }));
        var result = Read("($a[0].Reading)[-1]", new[] { item });
        Assert.False(result.RequiresExplicitEvaluation);
        Assert.Equal(34, Assert.Single(result.OutputObjects));
    }

    [Theory]
    [InlineData("$a['team''s report'].Reading[-1]")]
    [InlineData("($a[\"Team's report\"]).Reading[-1]")]
    public void ReadsAQuotedDictionaryKeyAndTraversesTheStoredValue(string expression)
    {
        var item = new PSObject();
        item.Members.Add(new PSNoteProperty("Reading", new[] { 12, 34 }));
        var map = new Hashtable(StringComparer.OrdinalIgnoreCase) { ["Team's report"] = item };
        var result = Read(expression, PSObject.AsPSObject(map));
        Assert.False(result.RequiresExplicitEvaluation);
        Assert.Equal(34, Assert.Single(result.OutputObjects));
    }

    [Fact]
    public void AStoredNullDictionaryValueIsDifferentFromAMissingKey()
    {
        var map = new Dictionary<string, object?> { ["Report"] = null };
        var result = Read("$a['Report']", map);
        Assert.False(result.RequiresExplicitEvaluation);
        Assert.Null(Assert.Single(result.OutputObjects));
        AssertManual(Read("$a['report']", map));
    }

    [Theory]
    [InlineData("$a[$key]")]
    [InlineData("$a[\"$key\"]")]
    [InlineData("$a['Missing']")]
    [InlineData("${a}?['Report']")]
    public void ComputedMissingAndConditionalKeysStayManual(string expression) =>
        AssertManual(Read(expression, new Hashtable { ["Report"] = 9 }));

    [Fact]
    public void RejectsCustomComparersAndMixedKeyTypesWithoutLookup()
    {
        var comparer = new PausedEditorComparerTrap();
        var map = new Dictionary<string, int>(comparer) { ["Report"] = 9 };
        comparer.Reset();
        AssertManual(Read("$a['Report']", map));
        Assert.Equal(0, comparer.Calls);
        AssertManual(Read("$a['Report']", new Hashtable { ["Report"] = 9, [0] = 12 }));
    }

    [Fact]
    public void AStoredNullIsDifferentFromAnUnavailableIndex()
    {
        var result = Read("$a[0]", new object?[] { null });
        Assert.False(result.RequiresExplicitEvaluation);
        Assert.Null(Assert.Single(result.OutputObjects));
    }

    [Theory]
    [InlineData("$a[2]")]
    [InlineData("$a[-3]")]
    [InlineData("$a[-2147483648]")]
    [InlineData("$a[(0 + 0)]")]
    [InlineData("$a[$index]")]
    [InlineData("$a[0,1]")]
    [InlineData("$a['0']")]
    [InlineData("${a}?[0]")]
    public void LeavesNonliteralUnsupportedAndOutOfBoundsSubscriptsManual(string expression)
    {
        AssertManual(Read(expression, new[] { 12, 99 }));
    }

    [Fact]
    public void NeverUsesAnIndexerOrReadsAnUnsupportedArrayShape()
    {
        var probe = new IndexerProbe();
        AssertManual(Read("$a[0]", PSObject.AsPSObject(probe)));
        Assert.Equal(0, probe.Reads);
        AssertManual(Read("$a[0]", new int[2, 2]));
        AssertManual(Read("$a[0]", Array.CreateInstance(typeof(int), [2], [1])));
        AssertManual(Read("$a[0]", null));
        var item = new PSObject();
        item.Members.Add(new PSScriptProperty("Probe", ScriptBlock.Create("throw 'Do not invoke the getter'")));
        AssertManual(Read("$a[0].Probe", new[] { item }));
    }

    private static DebuggerWatchResult Read(string expression, object? storedValue) =>
        AutomaticWatchExpression.Read(AutomaticWatchExpression.Parse(expression), (VariablePath path, out object? value) =>
        {
            Assert.Equal("a", path.UserPath);
            value = storedValue;
            return true;
        });

    private static void AssertManual(DebuggerWatchResult result)
    {
        Assert.True(result.RequiresExplicitEvaluation);
        Assert.Empty(result.OutputObjects);
        Assert.Empty(result.Errors);
    }

    private sealed class IndexerProbe
    {
        public int Reads { get; private set; }
        public int this[int index] => ++Reads + index;
    }
}
