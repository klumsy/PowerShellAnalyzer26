using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Management.Automation;
using System.Xml;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ObjectInspectionServiceTests
{
    private readonly ObjectInspectionService _service = new();

    [Fact]
    public void CapturesOnlyDeclaredClrCategoriesWithoutReadingValuesOrConstructingAttributes()
    {
        var probe = new CategoryProbe();
        var target = PSObject.AsPSObject(probe);
        target.Properties.Add(new PSNoteProperty(nameof(CategoryProbe.Shadowed), "captured"));

        var entries = _service.Inspect(target, evaluateDeferred: false).SummaryEntries.ToDictionary(entry => entry.Name);

        Assert.Equal("Telemetry", entries[nameof(CategoryProbe.Reading)].Category);
        Assert.Equal("Not read (live evaluation)", entries[nameof(CategoryProbe.Reading)].Value);
        Assert.Null(entries[nameof(CategoryProbe.Derived)].Category);
        Assert.Null(entries[nameof(CategoryProbe.Blank)].Category);
        Assert.Null(entries[nameof(CategoryProbe.Field)].Category);
        Assert.Null(entries[nameof(CategoryProbe.Shadowed)].Category);
        Assert.Equal("captured", entries[nameof(CategoryProbe.Shadowed)].Value);
        Assert.Equal(0, probe.GetterCalls);

        var read = _service.Inspect(target).SummaryEntries.ToDictionary(entry => entry.Name);
        Assert.Equal("Telemetry", read[nameof(CategoryProbe.Reading)].Category);
        Assert.Equal("14", read[nameof(CategoryProbe.Reading)].Value);
        Assert.Equal(1, probe.GetterCalls);
    }

    private sealed class CategoryProbe
    {
        public int GetterCalls;
        public int Field = 1;
        [Category("Telemetry")]
        public int Reading
        {
            get
            {
                GetterCalls++;
                return 14;
            }
        }
        [Category("Should not escape onto an ETS member")]
        public string Shadowed => throw new InvalidOperationException("The ETS member shadows this getter.");
        [TrappedCategory]
        public int Derived => 2;
        [Category(" ")]
        public int Blank => 3;
    }

    private sealed class TrappedCategoryAttribute : CategoryAttribute
    {
        public TrappedCategoryAttribute() : base("Not a static CLR label") =>
            throw new InvalidOperationException("Must not instantiate attributes to group.");
    }

    [Fact]
    public void InspectsPsCustomObjectUsingPowerShellProperties()
    {
        var value = new PSObject();
        value.Properties.Add(new PSNoteProperty("Name", "Codex"));
        value.Properties.Add(new PSNoteProperty("Count", 3));

        var snapshot = _service.Inspect(value);

        Assert.Contains(snapshot.SummaryEntries, static entry => entry.Name == "Name" && entry.Value == "Codex");
        Assert.Contains(snapshot.SummaryEntries, static entry => entry.Name == "Count" && entry.Value == "3");
        Assert.Contains(snapshot.Tree[0].Children, static child => child.Name == "Name" && child.DisplayValue == "Codex");
    }

    [Fact]
    public void InspectsDictionaryEntriesAsChildNodes()
    {
        var value = new Hashtable
        {
            ["alpha"] = 1,
            ["beta"] = "two"
        };

        var snapshot = _service.Inspect(value);
        var root = Assert.Single(snapshot.Tree);

        Assert.Contains(root.Children, static child => child.Name == "alpha" && child.DisplayValue == "1");
        Assert.Contains(root.Children, static child => child.Name == "beta" && child.DisplayValue == "two");
    }

    [Fact]
    public void InspectsArraysWithIndexedChildren()
    {
        var value = new object?[] { "first", 2, null };

        var snapshot = _service.Inspect(value);
        var root = Assert.Single(snapshot.Tree);

        Assert.Contains(root.Children, static child => child.Name == "[0]" && child.DisplayValue == "first");
        Assert.Contains(root.Children, static child => child.Name == "[1]" && child.DisplayValue == "2");
        Assert.Contains(root.Children, static child => child.Name == "[2]" && child.DisplayValue == "<null>");
    }

    [Fact]
    public void OnlyActuallyCapturedCollectionItemsAreBrowseable()
    {
        var trapped = new TrappedEnumerable();
        var value = new PSObject();
        value.Properties.Add(new PSNoteProperty("Sequence", new[] { "Zulu", "Alpha", "Bravo" }));
        value.Properties.Add(new PSNoteProperty("Map", new OrderedDictionary { ["west"] = 7, ["east"] = 3 }));
        value.Properties.Add(new PSNoteProperty("Empty", Array.Empty<string>()));
        value.Properties.Add(new PSNoteProperty("Deferred", trapped));

        var captured = Assert.Single(_service.Inspect(value, evaluateDeferred: false).Tree);
        var sequence = Assert.Single(captured.Children, child => child.Name == "Sequence");
        var map = Assert.Single(captured.Children, child => child.Name == "Map");
        Assert.True(sequence.HasCapturedCollectionItems);
        Assert.Equal(["Zulu", "Alpha", "Bravo"], sequence.Children.Select(child => child.DisplayValue));
        Assert.True(map.HasCapturedCollectionItems);
        Assert.Equal(["$.Map['west']", "$.Map['east']"], map.Children.Select(child => child.CapturedPath));
        Assert.False(Assert.Single(captured.Children, child => child.Name == "Empty").HasCapturedCollectionItems);
        Assert.False(Assert.Single(captured.Children, child => child.Name == "Deferred").HasCapturedCollectionItems);
        Assert.All(Assert.Single(_service.Inspect(value, maxDepth: 1, evaluateDeferred: false).Tree).Children,
            node => Assert.False(node.HasCapturedCollectionItems));
        Assert.Equal(0, trapped.Calls);
    }

    [Fact]
    public void CapturedPathsDistinguishNestedPropertiesSequencePositionsAndDictionaryKeys()
    {
        var value = new PSObject();
        value.Properties.Add(new PSNoteProperty("Name.with'quote", new OrderedDictionary
        {
            ["0"] = new object?[] { null, "first" },
            ["a[b]\\c\nd\u2028e"] = "second",
            [(object)0] = "third",
            ["[0]"] = "fourth"
        }));

        var root = Assert.Single(_service.Inspect(value, evaluateDeferred: false).Tree);
        Assert.Equal("$", root.CapturedPath);
        var dictionary = Assert.Single(root.Children);
        Assert.Equal("$.'Name.with''quote'", dictionary.CapturedPath);
        Assert.Collection(dictionary.Children,
            child =>
            {
                Assert.Equal("$.'Name.with''quote'['0']", child.CapturedPath);
                Assert.Equal(new[] { "$.'Name.with''quote'['0'][0]", "$.'Name.with''quote'['0'][1]" },
                    child.Children.Select(item => item.CapturedPath));
            },
            child => Assert.Equal("$.'Name.with''quote'['a[b]\\\\c\\nd\\u2028e']", child.CapturedPath),
            child => Assert.Equal("$.'Name.with''quote'[key#2]", child.CapturedPath),
            child => Assert.Equal("$.'Name.with''quote'['[0]']", child.CapturedPath));

        var generic = Assert.Single(_service.Inspect(new Dictionary<string, int> { ["Count"] = 1 }).Tree);
        Assert.Equal("$['Count']", Assert.Single(generic.Children).CapturedPath);
    }

    [Fact]
    public void SyntheticDiagnosticNodesHaveNoPathButDeferredPropertiesDo()
    {
        var value = new TrappedEnumerable();
        var safe = Assert.Single(_service.Inspect(value, evaluateDeferred: false).Tree);
        var failed = Assert.Single(_service.Inspect(value).Tree);

        Assert.Null(Assert.Single(safe.Children, node => node.Name == "(contents)").CapturedPath);
        Assert.Null(Assert.Single(failed.Children, node => node.Name == "(read failed)").CapturedPath);
        var deferred = Assert.Single(Assert.Single(_service.Inspect(new ThrowingNode(), evaluateDeferred: false).Tree)
            .Children, node => node.Name == nameof(ThrowingNode.Broken));
        Assert.Equal("$.Broken", deferred.CapturedPath);
    }

    [Fact]
    public void DetectsCyclesWithoutRecursingForever()
    {
        var node = new LoopNode();
        node.Next = node;

        var snapshot = _service.Inspect(node, maxDepth: 4);
        var root = Assert.Single(snapshot.Tree);
        var next = Assert.Single(root.Children, static child => child.Name == nameof(LoopNode.Next));

        Assert.Equal("<cycle>", next.DisplayValue);
    }

    [Fact]
    public void CapturesPropertyGetterErrors()
    {
        var snapshot = _service.Inspect(new ThrowingNode());
        var root = Assert.Single(snapshot.Tree);
        var broken = Assert.Single(root.Children, static child => child.Name == nameof(ThrowingNode.Broken));

        Assert.Contains("<error:", broken.DisplayValue, StringComparison.Ordinal);
    }

    [Fact]
    public void PreviewSkipsCustomGettersStringificationAndEnumeration()
    {
        var trap = new TrappedEnumerable();
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Identity", "Known"));
        target.Properties.Add(new PSNoteProperty("Children", trap));
        target.Properties.Add(new PSScriptProperty("Name", ScriptBlock.Create("throw 'must not run'")));

        var preview = _service.Inspect(target, previewOnly: true);
        Assert.True(preview.IsPreview);
        Assert.All(preview.SummaryEntries, entry => Assert.False(entry.IsWritable));
        Assert.DoesNotContain(preview.SummaryEntries, entry => entry.Name == "Name");
        Assert.Equal(nameof(TrappedEnumerable), Assert.Single(preview.SummaryEntries, entry => entry.Name == "Children").Value);
        Assert.Equal("Identity=Known", new ObjectDisplayTextService().DescribePassiveIdentity(target));
        Assert.Equal("Identity=Known", preview.PassiveObjectIdentity);
        Assert.Equal(0, trap.Calls);
    }

    [Fact]
    public void PassiveIdentityUsesConfirmedNotesRatherThanDeferredMembersOrLiveObjects()
    {
        var target = new PSObject();
        target.Properties.Add(new PSScriptProperty("Name", ScriptBlock.Create("throw 'must not run'")));
        target.Properties.Add(new PSNoteProperty("Count", 5));
        target.Properties.Add(new PSNoteProperty("displayname", "Before"));

        var before = _service.Inspect(target, evaluateDeferred: false);
        target.Properties["displayname"].Value = "After";
        var after = _service.Inspect(target, evaluateDeferred: false);

        Assert.Equal("Before", before.PassiveObjectIdentity);
        Assert.Equal("After", after.PassiveObjectIdentity);
        Assert.Equal(new ObjectDisplayTextService().DescribePassiveIdentity(target), after.PassiveObjectIdentity);
        Assert.False(Assert.Single(after.SummaryEntries, entry => entry.Name == "Name").IsDirectNote);
        Assert.True(Assert.Single(after.SummaryEntries, entry => entry.Name == "displayname").IsDirectNote);
    }

    [Fact]
    public void InspectsXmlDocumentsAsObjectGraphs()
    {
        var xml = new XmlDocument();
        xml.LoadXml("<root><item>42</item></root>");

        var snapshot = _service.Inspect(xml);
        var root = Assert.Single(snapshot.Tree);

        Assert.Equal("XmlDocument", root.TypeName);
        Assert.Contains(root.Children, static child => child.Name == "DocumentElement");
    }

    [Fact]
    public void PreviewDoesNotAskAnXmlAdapterForDerivedVirtualTypeNames()
    {
        var xml = new VirtualXml();
        var snapshot = _service.Inspect(new PSObject(xml), previewOnly: true);
        Assert.True(snapshot.IsPreview);
        Assert.Equal(typeof(VirtualXml).FullName, snapshot.TypeName);
        Assert.Equal(0, xml.Reads);
    }

    private sealed class VirtualXml : XmlDocument
    {
        public int Reads { get; private set; }
        public override string NamespaceURI
        {
            get
            {
                Reads++;
                return base.NamespaceURI;
            }
        }
    }

    private sealed class LoopNode
    {
        public LoopNode? Next { get; set; }
    }

    private sealed class ThrowingNode
    {
        public string Stable => "ok";

        public string Broken => throw new InvalidOperationException("boom");
    }

    private sealed class TrappedEnumerable : IEnumerable
    {
        public int Calls { get; private set; }
        public IEnumerator GetEnumerator()
        {
            Calls++;
            throw new InvalidOperationException("must not enumerate");
        }
        public override string ToString()
        {
            Calls++;
            throw new InvalidOperationException("must not format");
        }
    }
}
