using System.Globalization;
using System.Management.Automation;
using System.Security;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerArrayPreviewTests
{
    [Theory]
    [InlineData(0, "[] (0 items)")]
    [InlineData(1, "[1] (1 items)")]
    [InlineData(8, "[1, 2, 3, 4, 5, 6, 7, 8] (8 items)")]
    [InlineData(10, "[1, 2, 3, 4, 5, 6, 7, 8, ...] (10 items)")]
    public void PrimitiveVectorsShowAtMostEightElementsAndTheirTotalLength(int count, string expected)
    {
        var values = Enumerable.Range(1, count).ToArray();
        var display = AssertSummary(values);

        if (count == 1)
        {
            Assert.Contains(display, new[] { expected, "[1] (1 item)" });
        }
        else
        {
            Assert.Equal(expected, display);
        }
    }

    [Fact]
    public void PrimitiveVectorFormattingIsCultureInvariant()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal("[1.5, -2.25] (2 items)", AssertSummary(new[] { 1.5, -2.25 }));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void StringVectorsQuoteAndEscapeSpecialCharacters()
    {
        string?[] values = ["", "a,b", "a\"b\\c\r\n\t", null];
        Assert.Equal("""["", "a,b", "a\"b\\c\r\n\t", <null>] (4 items)""", AssertSummary(values));
    }

    [Fact]
    public void StringPreviewsStayBoundedEvenWhenEscapingExpandsTheirText()
    {
        var longString = "start-" + new string('\n', 16_384) + "-unseen-tail";
        var display = AssertSummary(new[] { longString, "next" });

        Assert.Matches("""^\["start-(?:\\n)+"\.\.\., "next"\] \(2 items\)$""", display);
        Assert.DoesNotContain('\n', display);
        Assert.DoesNotContain("unseen-tail", display);
        Assert.True(display.Length <= DebuggerLocalPreview.MaximumQuotedArrayItemLength + """["..., "next"] (2 items)""".Length);
    }

    [Fact]
    public void ObjectVectorsRedactDirectSensitiveElementsAndSkipUnsafeOrNestedValues()
    {
        using var secret = new SecureString();
        secret.AppendChar('x');
        var credential = new PSCredential("not-for-display", secret);
        var trap = new DebuggerDataTipTrap();
        object?[] values = [1, secret, credential, trap, new[] { 234 }, null, "safe", null];
        values[^1] = values;

        Assert.Equal(
            """[1, <secure value>, <credential>, <type only>, <type only>, <null>, "safe", <type only>] (8 items)""",
            AssertSummary(values));
        Assert.Equal(0, trap.Calls);
    }

    [Fact]
    public void OnlySupportedClrVectorsGetPreviews()
    {
        using var secret = new SecureString();
        secret.AppendChar('x');
        var trap = new DebuggerDataTipTrap();
        Array[] arrays =
        [
            new[] { secret },
            new[] { new PSCredential("not-for-display", secret) },
            new[] { trap },
            new[] { new[] { 1 } },
            new int[1, 1] { { 1 } },
            Array.CreateInstance(typeof(int), [1], [1])
        ];

        foreach (var array in arrays)
        {
            Assert.Equal((array.GetType().FullName, (string?)null), DebuggerLocalPreview.Describe(array));
            var captured = DebuggerLocalPreview.Capture("local", array);
            Assert.True(captured.IsTypeOnly);
            Assert.False(captured.IsSummary);
            Assert.Equal("<type only>", captured.DisplayValue);
            Assert.Same(array, captured.RawValue);
        }

        Assert.Equal(0, trap.Calls);
    }

    [Fact]
    public void WrappedVectorUsesItsClrTypeAndPreservesOrdinaryInspectionAccess()
    {
        var values = new[] { "first", "second" };
        var wrapped = new PSObject(values);
        Assert.Equal("""["first", "second"] (2 items)""", AssertSummary(values, wrapped));

        var scalar = DebuggerLocalPreview.Capture("local", 3);
        Assert.False(scalar.IsSummary);
        Assert.False(scalar.IsTypeOnly);
        Assert.Equal("3", scalar.DisplayValue);
    }

    [Fact]
    public void PrivateSnapshotHelperRetainsOnlyAllowedScalarsWithoutTheirWrappers()
    {
        using var secret = new SecureString();
        secret.AppendChar('x');
        var trap = new DebuggerDataTipTrap();
        var credential = new PSCredential("not-for-display", secret);
        var wrapped = new PSObject("safe");
        wrapped.Properties.Add(new PSNoteProperty("liveReference", trap));

        Assert.True(DebuggerLocalPreview.TryGetScalarSnapshot(wrapped, out var value));
        Assert.Equal("safe", Assert.IsType<string>(value));
        Assert.True(DebuggerLocalPreview.TryGetScalarSnapshot(null, out var empty));
        Assert.Null(empty);

        object[] rejected = [new[] { 1 }, new PSObject(new object[] { 1 }), trap, secret, new PSObject(credential)];
        foreach (var raw in rejected)
        {
            Assert.False(DebuggerLocalPreview.TryGetScalarSnapshot(raw, out var snapshot));
            Assert.Null(snapshot);
        }

        Assert.Equal(0, trap.Calls);
    }

    private static string AssertSummary(Array values, PSObject? wrapper = null)
    {
        object raw = (object?)wrapper ?? values;
        var captured = DebuggerLocalPreview.Capture("local", raw);

        Assert.Equal("local", captured.Name);
        Assert.Equal(values.GetType().FullName, captured.TypeName);
        Assert.True(captured.IsSummary);
        Assert.False(captured.IsTypeOnly);
        Assert.Same(raw, captured.RawValue);
        Assert.Equal((captured.TypeName, captured.DisplayValue), DebuggerLocalPreview.Describe(raw));
        return captured.DisplayValue;
    }
}
