using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation;
using System.Security;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLocalStructureCaptureTests
{
    [Fact]
    public void HashtableBrowseDoesNotUseAnUntrustedComparerOrWatchItsKeys()
    {
        var comparer = new CountingComparer();
        var table = new Hashtable(comparer) { ["Station"] = "North" };
        var before = comparer.Calls;
        var structure = Assert.IsType<DebugCapturedLocalStructure>(new DebuggerLocalStructureCapture().Capture(table));
        var member = Assert.Single(structure.Members);
        Assert.Equal(("['Station']", "North"), (member.Name, member.Value));
        Assert.Null(member.WatchSuffix);
        Assert.Equal(before, comparer.Calls);
    }

    [Fact]
    public void WatchPathsRoundTripLiteralKeysAndDoNotInferAnAddressFromDisplayText()
    {
        var bag = new PSObject();
        var map = new OrderedDictionary(StringComparer.Ordinal)
        {
            ["O'Brien"] = "upper",
            ["o'Brien"] = "lower",
            ["relay'; Get-Date; '"] = "literal text",
            ["configuration"] = "cannot parse passively",
        };
        bag.Properties.Add(new PSNoteProperty("Relay map", new object[] { map }));
        bag.Properties.Add(new PSScriptProperty("Computed", ScriptBlock.Create("throw 'must not call'")));
        var capture = new DebuggerLocalStructureCapture().Capture(bag)!;
        var entries = Assert.Single(capture.Members[0].Children).Children;
        Assert.Equal(".'Relay map'[0]['O''Brien']", entries[0].WatchSuffix);
        foreach (var (entry, value) in entries.Take(3).Zip(new[] { "upper", "lower", "literal text" }))
        {
            var parsed = AutomaticWatchExpression.Parse("$bag" + entry.WatchSuffix);
            Assert.NotNull(parsed);
            var result = AutomaticWatchExpression.Read(parsed, (VariablePath path, out object? target) =>
            {
                Assert.Equal("bag", path.UserPath);
                target = bag;
                return true;
            });
            Assert.Equal(value, result.DisplayValue);
            Assert.False(result.RequiresExplicitEvaluation);
        }
        Assert.Null(entries[3].WatchSuffix);
        Assert.Null(capture.Members[1].WatchSuffix);
    }

    [Fact]
    public void ReadsStoredMembersWithoutInvokingGettersOrFormatting()
    {
        var probe = new ThrowingProbe();
        using var secret = new SecureString();
        secret.AppendChar('s');
        var credential = new PSCredential("not shown", secret);
        var map = new OrderedDictionary { ["O'Brien"] = probe, [(object)42] = null };
        var bag = new PSObject();
        bag.Properties.Add(new PSNoteProperty("Details", new object?[] { map, credential, secret }));
        bag.Properties.Add(new PSScriptProperty("Computed", ScriptBlock.Create("throw 'not read'")));

        var snapshot = Assert.IsType<DebugCapturedLocalStructure>(new DebuggerLocalStructureCapture().Capture(bag));
        var details = snapshot.Members[0].Children;
        Assert.Equal(("Details", "3 items"), (snapshot.Members[0].Name, snapshot.Members[0].Value));
        Assert.Equal(("Computed", "Not read"), (snapshot.Members[1].Name, snapshot.Members[1].Value));
        Assert.Equal(new[] { "2 entries", "<credential>", "<secure value>" }, details.Select(member => member.Value));
        Assert.Equal(new[] { "['O''Brien']", "[entry 1]" }, details[0].Children.Select(member => member.Name));
        Assert.Equal(new[] { "<type only>", "<null>" }, details[0].Children.Select(member => member.Value));
        Assert.DoesNotContain("not shown", Flatten(snapshot.Members).Select(member => member.Value));
        map["O'Brien"] = 99;
        bag.Properties["Details"].Value = "updated";
        Assert.Equal("<type only>", details[0].Children[0].Value);
    }

    [Fact]
    public void BoundsNestedBranchesAndTheTotalStopAndDoesNotConfuseCyclesWithSharedChildren()
    {
        var shared = new int[] { 4, 7 };
        var repeated = new object[3];
        repeated[0] = repeated;
        repeated[1] = repeated[2] = shared;
        var capture = new DebuggerLocalStructureCapture();
        var cycle = Assert.IsType<DebugCapturedLocalStructure>(capture.Capture(repeated));
        Assert.Equal("<cycle>", cycle.Members[0].Value);
        Assert.Equal(new[] { "4", "7" }, cycle.Members[1].Children.Select(member => member.Value));
        Assert.Equal(new[] { "4", "7" }, cycle.Members[2].Children.Select(member => member.Value));

        object deep = 17;
        for (var i = 0; i < 20; i++)
        {
            deep = new[] { deep };
        }
        var depthLimited = Assert.IsType<DebugCapturedLocalStructure>(capture.Capture(deep));
        var depthMembers = Flatten(depthLimited.Members).ToArray();
        Assert.Equal(DebuggerLocalStructureCapture.MaxDepth, depthMembers.Length);
        Assert.Contains("capture limit", depthMembers[^1].Value);

        var wide = Enumerable.Range(0, 30).Select(_ => new int[30]).ToArray();
        var bounded = new DebuggerLocalStructureCapture();
        var total = 0;
        for (var i = 0; i < 12 && bounded.Capture(wide) is { } structure; i++)
        {
            var all = Flatten(structure.Members).ToArray();
            Assert.InRange(all.Length, 1, DebuggerLocalStructureCapture.MaxNodesPerLocal);
            Assert.All(all, member => Assert.InRange(member.Children.Count, 0, DebuggerLocalStructureCapture.MaxMembersPerBranch));
            Assert.Contains("capture limit", structure.Summary);
            total += all.Length;
        }
        Assert.Equal(DebuggerLocalStructureCapture.MaxNodesPerStop, total);
        Assert.Null(bounded.Capture(wide));
    }

    private static IEnumerable<DebugCapturedLocalMember> Flatten(IReadOnlyList<DebugCapturedLocalMember> members)
    {
        foreach (var member in members)
        {
            yield return member;
            foreach (var child in Flatten(member.Children))
            {
                yield return child;
            }
        }
    }

    private sealed class ThrowingProbe
    {
        public override string ToString() => throw new InvalidOperationException("Do not format unknown objects.");
    }

    private sealed class CountingComparer : IEqualityComparer
    {
        internal int Calls { get; private set; }
        public new bool Equals(object? left, object? right)
        {
            Calls++;
            return StringComparer.Ordinal.Equals(left as string, right as string);
        }

        public int GetHashCode(object value)
        {
            Calls++;
            return StringComparer.Ordinal.GetHashCode((string)value);
        }
    }
}
