using System.Collections;
using System.Globalization;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCollectionEditIntegrationTests
{
    [Fact]
    public async Task ResultsCollectionLeaseRequiresTheSamePathContainerAndCapturedValue()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("results-collection");
        var output = await RunAsync(session, """
            $station = [pscustomobject]@{ Rates = [int[]]@(12, 24) }
            [pscustomobject]@{ Stations = [ordered]@{ 'North Pier' = $station } }
            """, token);
        var root = Assert.IsType<PSObject>(Assert.Single(output.OutputObjects));
        var stations = Assert.IsAssignableFrom<IDictionary>(root.Properties["Stations"].Value);
        var station = Assert.IsType<PSObject>(stations["North Pier"]);
        var original = station.Properties["Rates"].Value;
        const string path = "$.Stations['North Pier'].Rates";
        var snapshot = await CaptureAsync(session, root, token);
        Assert.Null(await session.OpenResultCollectionEditAsync(root, snapshot, path, root, original, token));
        Assert.Null(await session.OpenResultCollectionEditAsync(root, snapshot, "$.Stations.Rates", station, original, token));
        Assert.Null(await session.OpenResultCollectionEditAsync(root, snapshot, path, station, new[] { 12, 24 }, token));
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenResultCollectionEditAsync(root, snapshot, path, station, original, token));
        Assert.Equal(path, draft.PropertyName);

        var peer = new PSObject();
        peer.Properties.Add(new PSNoteProperty("Rates", original));
        stations["North Pier"] = peer;
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["30"], token)).Snapshot);
        Assert.Same(original, station.Properties["Rates"].Value);
        Assert.Same(original, peer.Properties["Rates"].Value);
        Assert.Null(await session.OpenResultCollectionEditAsync(root, await CaptureAsync(session, root, token),
            path, station, original, token));
    }

    [Fact]
    public async Task TypedListRetainsItsClrTypeAndOnlyReplacesTheSelectedProperty()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("live-typed-list");
        var output = await RunAsync(session, """
            $values = [System.Collections.Generic.List[int]]::new()
            $values.Add(12)
            $values.Add(24)
            [pscustomobject]@{ Rates = $values; Original = $values }
            """, token);
        var target = Assert.IsType<PSObject>(Assert.Single(output.OutputObjects));
        var original = Assert.IsType<List<int>>(Unwrap(target.Properties["Rates"].Value));
        var snapshot = await CaptureAsync(session, target, token);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Rates", token));
        Assert.Equal(["12", "24"], draft.Items);
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["untyped", "7"], token)).Snapshot);
        Assert.Same(original, Unwrap(target.Properties["Rates"].Value));

        var result = await session.ApplyInspectorCollectionEditAsync(draft, ["24", "18", "36"], token);
        var applied = Assert.IsType<ObjectInspectionSnapshot>(result.Snapshot);
        var replacement = Assert.IsType<List<int>>(target.Properties["Rates"].Value);
        Assert.NotSame(original, replacement);
        Assert.Equal([24, 18, 36], replacement);
        Assert.Same(original, Unwrap(target.Properties["Original"].Value));
        Assert.Equal([12, 24], original);
        Assert.Equal(["24", "18", "36"], Child(applied, "Rates").Children.Select(row => row.DisplayValue));

        var reopened = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, applied, "Rates", token));
        replacement[1] = 90;
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(reopened, ["31"], token)).Snapshot);
        Assert.Same(replacement, target.Properties["Rates"].Value);
        Assert.Equal([24, 90, 36], replacement);

        static object? Unwrap(object? value) => value is PSObject ps ? ps.BaseObject : value;
    }

    [Fact]
    public async Task NestedListEditRequiresTheSameContainingListItemAndRejectsAnUnsupportedCollection()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("nested-typed-list");
        var first = new PSObject();
        var original = new List<string?> { "ridge", null };
        first.Properties.Add(new PSNoteProperty("Labels", original));
        var people = new List<PSObject> { first };
        var target = new PSObject();
        var custom = new CustomList { 1 };
        target.Properties.Add(new PSNoteProperty("People", people));
        target.Properties.Add(new PSNoteProperty("Custom", custom));
        target.Properties.Add(new PSNoteProperty("Oversized", Enumerable.Range(1, 21).ToList()));
        var decorated = PSObject.AsPSObject(new List<int> { 10 });
        decorated.TypeNames.Insert(0, "Custom.TelemetryValues");
        target.Properties.Add(new PSNoteProperty("Decorated", decorated));

        var snapshot = await CaptureAsync(session, target, token);
        foreach (var name in new[] { "People", "Custom", "Oversized", "Decorated" })
            Assert.Null(await session.OpenInspectorCollectionEditAsync(target, snapshot, name, token));
        Assert.Equal(0, custom.EnumerationCount);

        const string path = "$.People[0].Labels";
        var draft = await OpenNested(snapshot);
        Assert.True(draft.AllowsNull);
        Assert.Equal(new[] { "ridge", null }, draft.Items);
        var other = new PSObject();
        other.Properties.Add(new PSNoteProperty("Labels", original));
        people[0] = other;
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["wrong owner"], token)).Snapshot);
        Assert.Same(original, first.Properties["Labels"].Value);
        people[0] = first;

        draft = await OpenNested(await CaptureAsync(session, target, token));
        var applied = await session.ApplyInspectorCollectionEditAsync(draft, [null, "harbor"], token);
        Assert.Null(applied.Error);
        Assert.Equal(new[] { null, "harbor" }, Assert.IsType<List<string?>>(first.Properties["Labels"].Value));
        Assert.Same(original, other.Properties["Labels"].Value);

        async Task<InspectorCollectionEditDraft> OpenNested(ObjectInspectionSnapshot capture) =>
            Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorNestedCollectionEditAsync(target, capture, path, token));
    }

    private sealed class CustomList : List<int>, IEnumerable
    {
        public int EnumerationCount { get; private set; }

        IEnumerator IEnumerable.GetEnumerator()
        {
            EnumerationCount++;
            throw new InvalidOperationException("Passive inspection must not enumerate a custom list.");
        }
    }

    [Fact]
    public async Task MixedArrayRetainsExactObjectsMovesAndEditsLiteralsWithoutRunningCode()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("live-mixed-array");
        var output = await RunAsync(session, """
            $global:psaRetainedGetterReads = 0
            $survey = [pscustomobject]@{ Station = 'North Pier'; Ready = $true }
            $survey | Add-Member ScriptProperty Deferred { $global:psaRetainedGetterReads++; throw 'not evaluated' }
            $values = [object[]]@($survey, 7, 'inspect')
            [pscustomobject]@{ Plan = $values }
            [pscustomobject]@{ Plan = $values }
            """, token);
        var target = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var sibling = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Assert.IsType<object[]>(target.Properties["Plan"].Value);
        var held = Assert.IsType<PSObject>(original[0]);
        var snapshot = await CaptureAsync(session, target, token);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Plan", token));
        Assert.Equal(new string?[] { null, "7", "inspect" }, draft.Items);
        var retained = Assert.Single(draft.RetainedItems!).Value;
        Assert.Equal("North Pier", Assert.Single(retained.Children, row => row.Name == "Station").Text);
        Assert.Equal(ResultSnapshotKind.Deferred, Assert.Single(retained.Children, row => row.Name == "Deferred").Kind);

        Assert.Null((await session.ApplyInspectorMixedArrayEditAsync(draft, [new(null, 0)], token)).Snapshot);
        Assert.Null((await session.ApplyInspectorMixedArrayEditAsync(draft,
            [new(null, 0, KeepOriginal: true), new(null, 0, KeepOriginal: true)], token)).Snapshot);
        Assert.Null((await session.ApplyInspectorMixedArrayEditAsync(draft, [new("forged", 0, KeepOriginal: true)], token)).Snapshot);
        Assert.Null((await session.ApplyInspectorMixedArrayEditAsync(draft, [new(null, 1, KeepOriginal: true)], token)).Snapshot);
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, [null, "7", "inspect"], token)).Snapshot);
        Assert.Same(original, target.Properties["Plan"].Value);

        var result = await session.ApplyInspectorMixedArrayEditAsync(draft,
            [new("42", 1), new(null, 0, KeepOriginal: true), new("true", null, nameof(Boolean))], token);
        Assert.Null(result.Error);
        var updated = Assert.IsType<ObjectInspectionSnapshot>(result.Snapshot);
        var replacement = Assert.IsType<object[]>(target.Properties["Plan"].Value);
        Assert.Equal(42, replacement[0]);
        Assert.Same(held, replacement[1]);
        Assert.Equal(true, replacement[2]);
        Assert.Same(original, sibling.Properties["Plan"].Value);
        Assert.Equal(7, original[1]);
        Assert.Equal("inspect", original[2]);
        var branch = Child(updated, "Plan");
        Assert.Equal("$.Plan[1].Station", Assert.Single(branch.Children[1].Children, row => row.Name == "Station").CapturedPath);
        var reopened = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, updated, "Plan", token));
        Assert.Equal(1, Assert.Single(reopened.RetainedItems!).Key);
        replacement[1] = PSObject.AsPSObject(new object());
        Assert.Null((await session.ApplyInspectorMixedArrayEditAsync(reopened,
            [new("99", 0), new(null, 1, KeepOriginal: true)], token)).Snapshot);
        Assert.Same(replacement, target.Properties["Plan"].Value);
        Assert.Equal(42, replacement[0]);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaRetainedGetterReads"));
    }

    [Theory]
    [InlineData("Dictionary")]
    [InlineData("OrderedDictionary")]
    public async Task MixedMapRenamesOneRetainedKeyAndPreservesOriginalReferenceAndComparer(string type)
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("live-mixed-dictionary");
        var output = await RunAsync(session, $$"""
            $survey = [pscustomobject]@{ Station = 'North Pier'; Limits = [int[]](12, 24) }
            $map = [System.Collections.Generic.{{type}}[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
            $map.Add('North', $survey)
            $map.Add('Level', 7)
            [pscustomobject]@{ Stations = $map; Original = $map }
            """, token);
        var target = Assert.IsType<PSObject>(Assert.Single(output.OutputObjects));
        var original = Assert.IsAssignableFrom<IDictionary>(target.Properties["Stations"].Value);
        var held = Assert.IsType<PSObject>(original["North"]);
        var snapshot = await CaptureAsync(session, target, token);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Stations", token));
        var retainedIndex = Assert.Single(draft.RetainedItems!).Key;
        var keys = Assert.IsAssignableFrom<IReadOnlyList<string>>(draft.Keys);
        var literalIndex = Array.IndexOf(keys.ToArray(), "Level");
        Assert.Equal("North", keys[retainedIndex]);
        Assert.Null((await session.ApplyInspectorDictionaryEditAsync(draft, [
            new("NEW", null, retainedIndex, KeepOriginal: true), new("new", "40", literalIndex)
        ], token)).Snapshot);
        Assert.Same(held, original["North"]);

        var edited = await session.ApplyInspectorDictionaryEditAsync(draft, [
            new("O'Brien", null, retainedIndex, KeepOriginal: true), new("Level", "40", literalIndex)
        ], token);
        var updated = Assert.IsType<ObjectInspectionSnapshot>(edited.Snapshot);
        var replacement = Assert.IsAssignableFrom<IDictionary>(target.Properties["Stations"].Value);
        Assert.Same(held, replacement["o'brien"]);
        Assert.Equal(40, replacement["level"]);
        Assert.Same(original, target.Properties["Original"].Value);
        Assert.Equal(7, original["level"]);
        Assert.Equal(original.GetType(), replacement.GetType());
        Assert.Equal("$.Stations['O''Brien'].Station", Assert.Single(
            Assert.Single(Child(updated, "Stations").Children, row => row.Name == "O'Brien").Children, row => row.Name == "Station").CapturedPath);
        var reopened = await session.OpenInspectorNestedCollectionEditAsync(target, updated, "$.Stations['O''Brien'].Limits", token);
        Assert.Equal(new[] { "12", "24" }, reopened?.Items);
    }

    [Fact]
    public async Task OpaqueItemsNeverRunObjectHooksAndUnsafeReferencesRemainBrowseOnly()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("opaque-object-retention");
        var item = new ObjectWithHooks();
        var original = new object?[] { item, 11 };
        var target = ArrayTarget(original);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, await CaptureAsync(session, target, token), "Samples", token));
        var preview = Assert.Single(draft.RetainedItems!).Value;
        Assert.Equal(ResultSnapshotKind.Opaque, preview.Kind);
        Assert.Contains("not evaluated", preview.Text);
        Assert.Equal(nameof(ObjectWithHooks), ResultTableProjectionService.DescribeConfirmedItem(item));
        var applied = await session.ApplyInspectorMixedArrayEditAsync(draft,
            [new("23", 1), new(null, 0, KeepOriginal: true)], token);
        Assert.Null(applied.Error);
        var replacement = Assert.IsType<object[]>(target.Properties["Samples"].Value);
        Assert.Same(item, replacement[1]);
        Assert.Equal(23, replacement[0]);

        using var passphrase = new System.Security.SecureString();
        var sensitive = ArrayTarget(new object?[] { new PSCredential("fixture", passphrase), 11 });
        Assert.Null(await session.OpenInspectorCollectionEditAsync(sensitive,
            await CaptureAsync(session, sensitive, token), "Samples", token));
        var cycle = new object?[1];
        cycle[0] = cycle;
        var cyclic = ArrayTarget(cycle);
        Assert.Null(await session.OpenInspectorCollectionEditAsync(cyclic,
            await CaptureAsync(session, cyclic, token), "Samples", token));
    }

    private sealed class ObjectWithHooks
    {
        public string Unread => throw new InvalidOperationException("A getter must not run.");
        public override string ToString() => throw new InvalidOperationException("Formatting must not run.");
        public override bool Equals(object? obj) => throw new InvalidOperationException("User equality must not run.");
        public override int GetHashCode() => throw new InvalidOperationException("User hashing must not run.");
    }

    private const string SharedArrayScript = """
        $global:psaCollectionGetterReads = 0
        $global:psaCollectionOriginal = [int[]](4, 7, 9)
        $global:psaCollectionSelected = [pscustomobject]@{ Label = 'selected'; Samples = $global:psaCollectionOriginal }
        $global:psaCollectionSibling = [pscustomobject]@{ Label = 'sibling'; Samples = $global:psaCollectionOriginal }
        $global:psaCollectionSelected | Add-Member ScriptProperty Deferred {
            $global:psaCollectionGetterReads++
            ,$this.Samples
        }
        $global:psaCollectionSelected
        $global:psaCollectionSibling
        """;

    [Fact]
    public async Task NestedArrayEditPatchesEveryPathToTheOwningNoteWithoutUpdatingOtherReferences()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("nested-edit-array");
        var output = await RunAsync(session, """
            $global:psaNestedGetterReads = 0
            $samples = [int[]](12, 24)
            $plan = [pscustomobject]@{ Samples = $samples }
            $plan | Add-Member ScriptProperty Deferred { $global:psaNestedGetterReads++; ,$this.Samples }
            [pscustomobject]@{ Plan = $plan; Alias = $plan; Independent = [pscustomobject]@{ Samples = $samples } }
            """, ct);
        var target = Assert.IsType<PSObject>(Assert.Single(output.OutputObjects));
        var owner = Assert.IsType<PSObject>(target.Properties["Plan"].Value);
        Assert.Same(owner, target.Properties["Alias"].Value);
        var other = Assert.IsType<PSObject>(target.Properties["Independent"].Value);
        var original = Samples(owner);
        Assert.Same(original, Samples(other));
        var capture = await CaptureAsync(session, target, ct);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorNestedCollectionEditAsync(target, capture, "$.Plan.Samples", ct));
        Assert.Equal("$.Plan.Samples", draft.PropertyName);
        Assert.Equal(["12", "24"], draft.Items);
        Assert.Null(await session.OpenInspectorNestedCollectionEditAsync(target, capture, "$.Plan.Deferred", ct));
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["no", "25"], ct)).Snapshot);
        Assert.Same(original, Samples(owner));

        var applied = await session.ApplyInspectorCollectionEditAsync(draft, ["14", "25", "36"], ct);
        var updated = Assert.IsType<ObjectInspectionSnapshot>(applied.Snapshot);
        Assert.Same(owner, applied.Replacement?.Owner);
        Assert.Equal(new[] { 14, 25, 36 }, Samples(owner));
        Assert.Same(original, Samples(other));
        Assert.Equal(new[] { 12, 24 }, original);
        Assert.Equal(["14", "25", "36"], Assert.Single(Child(updated, "Plan").Children, node => node.Name == "Samples").Children.Select(node => node.DisplayValue));
        Assert.Equal(["14", "25", "36"], Assert.Single(Child(updated, "Alias").Children, node => node.Name == "Samples").Children.Select(node => node.DisplayValue));
        Assert.Equal(["12", "24"], Assert.Single(Child(updated, "Independent").Children).Children.Select(node => node.DisplayValue));
        Assert.Equal(["14", "25", "36"], (await session.OpenInspectorNestedCollectionEditAsync(target, updated, "$.Alias.Samples", ct))?.Items);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaNestedGetterReads"));
    }

    [Fact]
    public async Task MapTraversalSupportsACollectionAtTheInspectionDepthLimitAndQuotesExactKeys()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("nested-edit-map");
        var output = await RunAsync(session, """
            $rates = [System.Collections.Generic.OrderedDictionary[string,int]]::new([StringComparer]::OrdinalIgnoreCase)
            $rates.Add("O'Brien", 12)
            $station = [pscustomobject]@{ Limits = $rates }
            [pscustomobject]@{ Stations = [ordered]@{ 'North Bay' = $station }; Other = $rates }
            """, ct);
        var target = Assert.IsType<PSObject>(Assert.Single(output.OutputObjects));
        var capture = await CaptureAsync(session, target, ct);
        const string path = "$.Stations['North Bay'].Limits";
        var branch = Assert.Single(Assert.Single(Child(capture, "Stations").Children).Children);
        Assert.True(branch.CanEditNestedCollection);
        Assert.Empty(branch.Children);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorNestedCollectionEditAsync(target, capture, path, ct));
        Assert.Equal(["O'Brien"], draft.Keys);

        var result = await session.ApplyInspectorDictionaryEditAsync(draft, [new("D'Angelo", "41", 0)], ct);
        var updated = Assert.IsType<ObjectInspectionSnapshot>(result.Snapshot);
        var replacement = Assert.IsAssignableFrom<IDictionary>(result.Replacement?.Value);
        Assert.Equal(41, replacement["d'angelo"]);
        var key = Assert.Single(Assert.Single(Assert.Single(Child(updated, "Stations").Children).Children).Children);
        Assert.Equal(path + "['D''Angelo']", key.CapturedPath);
        Assert.Equal("41", key.DisplayValue);
        Assert.Equal("12", Assert.Single(Child(updated, "Other").Children).DisplayValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedCollectionDraftCannotFollowAReboundArrayPositionOrLaterPipeline(bool runNewPipeline)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("nested-edit-stale-route");
        var output = await RunAsync(session, """
            $owner = [pscustomobject]@{ Samples = [int[]](3, 4) }
            [pscustomobject]@{ Stations = @($owner) }
            """, ct);
        var target = Assert.IsType<PSObject>(Assert.Single(output.OutputObjects));
        var array = Assert.IsType<object[]>(target.Properties["Stations"].Value);
        var initial = Assert.IsType<PSObject>(array[0]);
        var capture = await CaptureAsync(session, target, ct);
        const string path = "$.Stations[0].Samples";
        var draft = Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorNestedCollectionEditAsync(target, capture, path, ct));
        if (runNewPipeline) await RunAsync(session, "42", ct);
        else array[0] = new PSObject();

        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["44"], ct)).Snapshot);
        Assert.Null(await session.OpenInspectorNestedCollectionEditAsync(target, capture, path, ct));
        Assert.Equal(new[] { 3, 4 }, Samples(initial));
    }

    [Fact]
    public async Task OversizedNonFiniteAndPreviewCollectionsStayReadOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("nested-edit-limits");
        var output = await RunAsync(session, """
            $holder = [pscustomobject]@{ Large = [int[]](1..21); NonFinite = [double[]]@([double]::NaN); Small = [int[]](5, 7) }
            [pscustomobject]@{ Holder = $holder }
            """, ct);
        var target = Assert.IsType<PSObject>(Assert.Single(output.OutputObjects));
        var capture = await CaptureAsync(session, target, ct);
        Assert.True(Assert.Single(Child(capture, "Holder").Children, node => node.Name == "Small").CanEditNestedCollection);
        foreach (var name in new[] { "Large", "NonFinite" })
        {
            var node = Assert.Single(Child(capture, "Holder").Children, child => child.Name == name);
            Assert.False(node.CanEditNestedCollection);
            Assert.Null(await session.OpenInspectorNestedCollectionEditAsync(target, capture, node.CapturedPath!, ct));
        }
        var preview = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(target, true, null, 0, ct));
        Assert.Null(await session.OpenInspectorNestedCollectionEditAsync(target, preview, "$.Holder.Small", ct));
    }

    [Theory]
    [InlineData("Dictionary")]
    [InlineData("OrderedDictionary")]
    public async Task NamedCollectionValuesKeepExactKeysComparerAndTheUneditedAlias(string kind)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-map");
        var output = await RunAsync(session, $$"""
            $map = [System.Collections.Generic.{{kind}}[string,int]]::new([StringComparer]::OrdinalIgnoreCase)
            $map.Add('North', 7); $map.Add("O'Brien", 4)
            [pscustomobject]@{ Routes = $map; Label = 'selected' }
            [pscustomobject]@{ Routes = $map; Label = 'sibling' }
            """, ct);
        var owner = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var sibling = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Map(owner);
        Assert.Same(original, Map(sibling));
        var capture = await CaptureAsync(session, owner, ct);
        Assert.True(Entry(capture, "Routes").CanEditCollection);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(owner, capture, "Routes", ct));
        Assert.Equal(["North", "O'Brien"], draft.Keys);
        Assert.Equal(["7", "4"], draft.Items);
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["incorrect", "10"], ct)).Snapshot);
        Assert.Same(original, Map(owner));
        var applied = await session.ApplyInspectorCollectionEditAsync(draft, ["7", "10"], ct);
        Assert.True(applied.Snapshot is not null, applied.Error);
        var replacement = Map(owner);
        Assert.NotSame(original, replacement);
        Assert.Equal(original.GetType(), replacement.GetType());
        Assert.Equal(new[] { "North", "O'Brien" }, replacement.Keys.Cast<string>());
        Assert.Equal(10, replacement["o'brien"]);
        Assert.Same(original, Map(sibling));
        Assert.Equal(4, original["o'brien"]);
        Assert.Equal("10", Assert.Single(Child(applied.Snapshot!, "Routes").Children,
            item => item.CapturedPath == "$.Routes['O''Brien']").DisplayValue);
        Assert.Equal(new object?[] { 7, 10 }, applied.ConfirmedItems);
        Assert.Equal(draft.Keys, applied.ConfirmedKeys);
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, draft.Items, ct)).Snapshot);
    }

    private static IDictionary Map(PSObject owner) =>
        Assert.IsAssignableFrom<IDictionary>(UnwrapScalar(owner.Properties["Routes"].Value));

    [Theory]
    [InlineData("generic")]
    [InlineData("ordered")]
    [InlineData("hashtable")]
    public async Task KeyEditsValidateAtomicallyAndCanRemoveOrRecreateTheLastEntry(string shape)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-keys");
        var initializer = shape switch
        {
            "generic" => "[System.Collections.Generic.OrderedDictionary[string,int]]::new([StringComparer]::OrdinalIgnoreCase)",
            "ordered" => "[ordered]@{}",
            _ => "@{}"
        };
        var output = await RunAsync(session, $$"""
            $map = {{initializer}}
            $map.Add('North', 7); $map.Add("O'Brien", 4)
            [pscustomobject]@{ Routes = $map; Label = 'selected' }
            [pscustomobject]@{ Routes = $map; Label = 'sibling' }
            """, ct);
        var owner = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var sibling = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Map(owner);
        var capture = await CaptureAsync(session, owner, ct);
        var draft = await Open(capture);
        var sourceIndex = Array.IndexOf(draft.Keys!.ToArray(), "O'Brien");
        Assert.Contains("unique", (await session.ApplyInspectorDictionaryEditAsync(draft,
            [new("Duplicate", "5", sourceIndex), new("duplicate", "8", null)], ct)).Error);
        Assert.Contains("Int32", (await session.ApplyInspectorDictionaryEditAsync(draft,
            [new("Renamed", "'not a literal number'", sourceIndex)], ct)).Error);
        Assert.Same(original, Map(owner));

        var applied = await session.ApplyInspectorDictionaryEditAsync(draft,
            [new("O'Brien renamed", "15", sourceIndex), new("East ramp", shape == "generic" ? "3" : "true", null,
                shape == "generic" ? null : "Boolean")], ct);
        var updated = Assert.IsType<ObjectInspectionSnapshot>(applied.Snapshot);
        Assert.Equal(original.GetType(), Map(owner).GetType());
        Assert.Equal(15, Assert.IsType<int>(Map(owner)["o'brien renamed"]));
        if (shape == "generic") Assert.Equal(3, Map(owner)["east ramp"]);
        else Assert.True(Assert.IsType<bool>(Map(owner)["east ramp"]));
        Assert.False(Map(owner).Contains("North"));
        Assert.Same(original, Map(sibling));
        Assert.Equal(4, original["o'brien"]);
        Assert.Equal(["O'Brien renamed", "East ramp"], applied.ConfirmedKeys);
        Assert.Equal("15", Assert.Single(Child(updated, "Routes").Children, node => node.CapturedPath == "$.Routes['O''Brien renamed']").DisplayValue);
        Assert.Null((await session.ApplyInspectorDictionaryEditAsync(draft, [], ct)).Snapshot);

        var cleared = await session.ApplyInspectorDictionaryEditAsync(await Open(updated), [], ct);
        Assert.NotNull(cleared.Snapshot);
        Assert.Empty(Map(owner));
        Assert.Empty(Child(cleared.Snapshot, "Routes").Children);
        var fromEmpty = await Open(await CaptureAsync(session, owner, ct));
        Assert.Empty(fromEmpty.Keys!);
        var added = await session.ApplyInspectorDictionaryEditAsync(fromEmpty,
            [new("Recovered", shape == "generic" ? "9" : "text", null)], ct);
        Assert.NotNull(added.Snapshot);
        Assert.Equal(shape == "generic" ? (object)9 : "text", Map(owner)["recovered"]);
        Assert.Same(original, Map(sibling));

        async Task<InspectorCollectionEditDraft> Open(ObjectInspectionSnapshot snapshot) => Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(owner, snapshot, "Routes", ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PowerShellLiteralEditPreservesMixedValueTypesAndReopensByKey(bool ordered)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-ps-literal");
        var shape = ordered ? "[ordered]" : "";
        var output = await RunAsync(session, $$"""
            $map = {{shape}}@{ Enabled = $true; Total = 7; Nick = 'Harbor'; Memo = $null }
            [pscustomobject]@{ Routes = $map; Label = 'selected' }
            [pscustomobject]@{ Routes = $map; Label = 'sibling' }
            """, ct);
        var first = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var second = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Map(first);
        var capture = await CaptureAsync(session, first, ct);
        Assert.True(Entry(capture, "Routes").CanEditCollection);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(first, capture, "Routes", ct));
        var keys = original.Keys.Cast<string>().ToArray();
        Assert.Equal(keys, draft.Keys);
        var expectedTypes = new Dictionary<string, InspectorCollectionValueType>
        {
            ["Enabled"] = new("Boolean", false), ["Total"] = new("Int32", false),
            ["Nick"] = new("String", true), ["Memo"] = new("String", true)
        };
        Assert.Equal(keys.Select(key => expectedTypes[key]), draft.ItemTypes);
        var staged = keys.Select(key => key switch
        {
            "Enabled" => "false",
            "Total" => "12",
            "Nick" => "",
            _ => "New note"
        }).ToArray();
        var invalid = (string[])staged.Clone();
        invalid[Array.IndexOf(keys, "Enabled")] = "1";
        Assert.Contains("Boolean", (await session.ApplyInspectorCollectionEditAsync(draft, invalid, ct)).Error);
        Assert.Same(original, Map(first));
        var result = await session.ApplyInspectorCollectionEditAsync(draft, staged, ct);
        Assert.True(result.Snapshot is not null, result.Error);
        var replacement = Map(first);
        Assert.Equal(original.GetType(), replacement.GetType());
        if (ordered)
        {
            Assert.Equal(keys, replacement.Keys.Cast<string>());
        }
        Assert.False(Assert.IsType<bool>(replacement["enabled"]));
        Assert.Equal(12, Assert.IsType<int>(replacement["total"]));
        Assert.Equal("", Assert.IsType<string>(replacement["nick"]));
        Assert.Equal("New note", replacement["memo"]);
        Assert.Same(original, Map(second));
        Assert.Equal(7, original["total"]);
        Assert.Null(original["memo"]);
        var reopened = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(first, result.Snapshot!, "Routes", ct));
        Assert.Equal(keys, reopened.Keys);
        Assert.Equal("12", reopened.Items[Array.IndexOf(keys, "Total")]);
    }

    [Fact]
    public async Task NamedStringSlotsDistinguishNullAndEmptyAndRetireOnAnAliasWrite()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-map-stale-values");
        var original = new Dictionary<string, string?>(StringComparer.Ordinal) { ["A"] = null, ["a"] = "" };
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Routes", original));
        var capture = await CaptureAsync(session, target, ct);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, capture, "Routes", ct));
        Assert.True(draft.AllowsNull);
        Assert.Equal(["A", "a"], draft.Keys);
        Assert.Equal(new string?[] { null, "" }, draft.Items);
        original["A"] = "competing write";
        var stale = await session.ApplyInspectorCollectionEditAsync(draft, ["", null], ct);
        Assert.Null(stale.Snapshot);
        Assert.Same(original, Map(target));
        Assert.Equal("competing write", original["A"]);
        Assert.Null(await session.OpenInspectorCollectionEditAsync(target, capture, "Routes", ct));

        var fresh = await CaptureAsync(session, target, ct);
        var draft2 = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, fresh, "Routes", ct));
        var result = await session.ApplyInspectorCollectionEditAsync(draft2, ["", null], ct);
        Assert.True(result.Snapshot is not null, result.Error);
        var replacement = Assert.IsType<Dictionary<string, string?>>(Map(target));
        Assert.Same(StringComparer.Ordinal, replacement.Comparer);
        Assert.Equal("", replacement["A"]);
        Assert.Null(replacement["a"]);
        Assert.Equal("competing write", original["A"]);
    }

    [Fact]
    public async Task CustomComparerAndPartiallyCapturedMapsHaveNoEditingAuthority()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-map-denied");
        var counter = new CountingComparer();
        var custom = new Dictionary<string, int>(counter) { ["north"] = 3 };
        var legacyCustom = new Hashtable(counter) { ["north"] = 3 };
        var ordered = new System.Collections.Specialized.OrderedDictionary { ["north"] = 3 };
        var paged = Enumerable.Range(0, 21).ToDictionary(i => i.ToString(CultureInfo.InvariantCulture));
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Custom", custom));
        target.Properties.Add(new PSNoteProperty("LegacyCustom", legacyCustom));
        target.Properties.Add(new PSNoteProperty("ReadOnly", ordered.AsReadOnly()));
        target.Properties.Add(new PSNoteProperty("Paged", paged));
        var before = counter.Calls;
        var capture = await CaptureAsync(session, target, ct);
        foreach (var name in new[] { "Custom", "LegacyCustom", "ReadOnly", "Paged" })
        {
            Assert.False(Entry(capture, name).CanEditCollection);
            Assert.Null(await session.OpenInspectorCollectionEditAsync(target, capture, name, ct));
        }
        Assert.Equal(before, counter.Calls);
    }

    [Fact]
    public async Task HashtableComparerProbeDoesNotWaitForACompetingMonitorOwner()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-map-monitor");
        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var map = new Hashtable { ["North"] = 3 };
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Routes", map));
        var contender = Task.Run(() =>
        {
            lock (map)
            {
                locked.SetResult();
                release.Task.GetAwaiter().GetResult();
            }
        }, ct);
        try
        {
            await locked.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            var captured = await CaptureAsync(session, target, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(Entry(captured, "Routes").CanEditCollection);
            Assert.Equal("3", Assert.Single(Child(captured, "Routes").Children).DisplayValue);
        }
        finally
        {
            release.TrySetResult();
            await contender;
        }
        var fresh = await CaptureAsync(session, target, ct);
        Assert.True(Entry(fresh, "Routes").CanEditCollection);
    }

    private sealed class CountingComparer : IEqualityComparer<string>, IEqualityComparer
    {
        public int Calls { get; private set; }

        public bool Equals(string? x, string? y)
        {
            Calls++;
            return StringComparer.Ordinal.Equals(x, y);
        }

        public int GetHashCode(string value)
        {
            Calls++;
            return StringComparer.Ordinal.GetHashCode(value);
        }

        bool IEqualityComparer.Equals(object? x, object? y) => Equals((string?)x, (string?)y);
        int IEqualityComparer.GetHashCode(object obj) => GetHashCode((string)obj);
    }

    [Fact]
    public async Task StagingIsPassiveAndApplyPatchesOnlyTheSelectedNoteAndCapture()
    {
        var ct = TestContext.Current.CancellationToken;
        await using IPowerShellSession session = new PowerShellSession("collection-edit-shared");
        var output = await RunAsync(session, SharedArrayScript, ct);
        Assert.Equal(2, output.OutputObjects.Count);
        var target = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var sibling = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Samples(target);
        Assert.Same(original, Samples(sibling));
        // Output formatting can read the getter during fixture setup, before any edit exists.
        await RunAsync(session, "$global:psaCollectionGetterReads = 0", ct);
        var snapshot = await CaptureAsync(session, target, ct);
        var siblingSnapshot = await CaptureAsync(session, sibling, ct);
        Assert.True(Entry(snapshot, "Deferred").CanReadLive);

        var discarded = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));
        Assert.Equal("Samples", discarded.PropertyName);
        Assert.False(discarded.AllowsNull);
        Assert.Equal(new[] { "4", "7", "9" }, discarded.Items);
        var staged = discarded.Items.ToArray();
        (staged[1], staged[2]) = (staged[2], staged[1]);
        staged[1] = "10";
        session.DiscardInspectorCollectionEdit(discarded);
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(discarded, staged, ct)).Snapshot);
        Assert.Equal(new[] { "4", "7", "9" }, discarded.Items);
        Assert.Same(original, Samples(target));
        Assert.Same(original, Samples(sibling));
        Assert.Equal(new[] { 4, 7, 9 }, original);

        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));
        Assert.NotSame(discarded, draft);
        var result = await session.ApplyInspectorCollectionEditAsync(draft, staged, ct);
        Assert.True(result.Snapshot is not null, result.Error);
        var updated = result.Snapshot!;
        var replacement = Samples(target);
        Assert.NotSame(original, replacement);
        Assert.Equal(new[] { 4, 10, 7 }, replacement);
        Assert.Equal(new object?[] { 4, 10, 7 }, result.ConfirmedItems);
        replacement[1] = 90;
        Assert.Equal(10, result.ConfirmedItems![1]);
        replacement[1] = 10;
        Assert.Same(original, Samples(sibling));
        Assert.Equal(new[] { 4, 7, 9 }, original);
        Assert.Same(replacement, Entry(updated, "Samples").RawValue);
        Assert.Same(original, Entry(siblingSnapshot, "Samples").RawValue);
        Assert.Equal(new (string?, string)[] { ("$.Samples[0]", "4"), ("$.Samples[1]", "10"), ("$.Samples[2]", "7") },
            Child(updated, "Samples").Children.Select(node => (node.CapturedPath, node.DisplayValue)));
        Assert.Equal("7", Child(snapshot, "Samples").Children[1].DisplayValue);
        Assert.True(updated.HasDeferredReads);
        Assert.Equal(Entry(snapshot, "Deferred"), Entry(updated, "Deferred"));
        Assert.Equal(Entry(snapshot, "Label"), Entry(updated, "Label"));
        Assert.Equal(Child(snapshot, "Deferred"), Child(updated, "Deferred"));
        Assert.Equal(Child(snapshot, "Label"), Child(updated, "Label"));

        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["1", "2", "3"], ct)).Snapshot);
        Assert.Same(replacement, Samples(target));
        var reopened = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, updated, "Samples", ct));
        Assert.Equal(new[] { "4", "10", "7" }, reopened.Items);
        var checkedInRunspace = await RunAsync(session, """
            $global:psaCollectionGetterReads
            [object]::ReferenceEquals($psaCollectionSibling.Samples, $psaCollectionOriginal)
            [object]::ReferenceEquals($psaCollectionSelected.Samples, $psaCollectionOriginal)
            $psaCollectionSelected.Samples[1]
            """, ct);
        Assert.Equal(new object?[] { 0, true, false, 10 }, checkedInRunspace.OutputObjects.Select(UnwrapScalar));
    }

    [Fact]
    public async Task NoOpApplyRetainsTheSharedArrayAndStillConsumesTheDraft()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-no-op");
        var output = await RunAsync(session, SharedArrayScript, ct);
        var target = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var sibling = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Samples(target);
        Assert.Same(original, Samples(sibling));
        var snapshot = await CaptureAsync(session, target, ct);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));

        // Different spellings of the same typed values are still a no-op.
        var result = await session.ApplyInspectorCollectionEditAsync(draft, ["04", "+7", " 9 "], ct);
        Assert.True(result.Snapshot is not null, result.Error);
        Assert.Null(result.ConfirmedItems);
        Assert.Same(original, Entry(result.Snapshot!, "Samples").RawValue);
        Assert.Same(original, Samples(target));
        Assert.Same(original, Samples(sibling));

        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["4", "10", "7"], ct)).Snapshot);
        Assert.Same(original, Samples(target));
        Assert.Same(original, Samples(sibling));
        Assert.Equal(new[] { 4, 7, 9 }, original);
    }

    [Fact]
    public async Task OpenRequiresTheOwningSessionTargetAndExactNonPreviewSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-owner");
        await using var other = new PowerShellSession("collection-edit-other");
        var output = await RunAsync(session, """
            [pscustomobject]@{ Samples = [int[]](1..20) }
            [pscustomobject]@{ Samples = [int[]](1..20) }
            """, ct);
        var target = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var sibling = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Samples(target);
        var snapshot = await CaptureAsync(session, target, ct);
        Assert.False(snapshot.HasDeferredReads);
        var preview = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(target, true, null, 0, ct));
        var invented = new ObjectInspectionService().Inspect(target, cancellationToken: ct, evaluateDeferred: false);
        foreach (var unowned in new[] { preview, invented, snapshot with { } })
        {
            Assert.Null(await session.OpenInspectorCollectionEditAsync(target, unowned, "Samples", ct));
        }
        Assert.Null(await other.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));
        Assert.Null(await session.OpenInspectorCollectionEditAsync(sibling, snapshot, "Samples", ct));

        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));
        Assert.Equal(20, draft.Items.Count);
        Assert.Equal("1", draft.Items[0]);
        Assert.Equal("20", draft.Items[^1]);
        Assert.Null((await other.ApplyInspectorCollectionEditAsync(draft, draft.Items, ct)).Snapshot);
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft with { }, draft.Items, ct)).Snapshot);
        var reversed = draft.Items.Reverse().ToArray();
        var applied = await session.ApplyInspectorCollectionEditAsync(draft, reversed, ct);
        Assert.True(applied.Snapshot is not null, applied.Error);
        Assert.Equal(Enumerable.Range(1, 20).Reverse(), Samples(target));
        Assert.Equal(Enumerable.Range(1, 20), Samples(sibling));

        // Restore the reference and contents without running a command. Replay must still fail.
        target.Properties["Samples"].Value = original;
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, reversed, ct)).Snapshot);
        Assert.Same(original, Samples(target));
    }

    [Fact]
    public async Task OpenRejectsPartialArbitraryRootAndIndirectCollectionsEvenWhenVisible()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-shapes");
        var output = await RunAsync(session, """
            Update-TypeData -TypeName PSA.CollectionEdit -MemberType NoteProperty -MemberName TypeData -Value ([int[]](4, 7)) -Force
            $bag = [pscustomobject]@{
                PSTypeName = 'PSA.CollectionEdit'
                Direct = [int[]](4, 7)
                Empty = [int[]]::new(0)
                Partial = [int[]](1..21)
                Untyped = [object[]](4, 7)
                Jagged = [int[][]]::new(1)
                Matrix = [int[,]]::new(1, 2)
                Offset = [Array]::CreateInstance([int], [int[]]@(2), [int[]]@(1))
                List = [System.Collections.Generic.List[int]]::new([int[]](4, 7))
                Dictionary = @{ a = 4; b = @{ nested = 7 } }
            }
            $bag | Add-Member AliasProperty Alias Direct
            $bag | Add-Member ScriptProperty Computed { ,$this.Direct } { $this.Direct = $args[0] }
            $bag
            ,$bag.Direct
            """, ct);
        Assert.Equal(2, output.OutputObjects.Count);
        var target = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var rootArray = Assert.IsType<int[]>(output.OutputObjects[1]);
        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(
            await session.InspectObjectAsync(target, false, null, 0, ct, evaluateDeferred: true));
        Assert.NotNull(Child(snapshot, "Partial").CollectionContinuation);
        Assert.Equal(typeof(int[]), Entry(snapshot, "Computed").ValueType);
        Assert.NotNull(await session.OpenInspectorCollectionEditAsync(target, snapshot, "Direct", ct));
        var empty = Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorCollectionEditAsync(target, snapshot, "Empty", ct));
        Assert.Empty(empty.Items);
        var mixedArray = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Untyped", ct));
        Assert.Equal(["4", "7"], mixedArray.Items);
        var mixedMap = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Dictionary", ct));
        Assert.Single(mixedMap.RetainedItems!);
        var knownList = Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorCollectionEditAsync(target, snapshot, "List", ct));
        Assert.Equal(["4", "7"], knownList.Items);
        foreach (var name in new[] { "Partial", "Jagged", "Matrix", "Offset", "Alias", "Computed", "TypeData" })
        {
            Assert.Contains(snapshot.SummaryEntries, entry => entry.Name == name);
            Assert.Null(await session.OpenInspectorCollectionEditAsync(target, snapshot, name, ct));
        }

        var adaptedTarget = new AdaptedArrayOwner();
        var adapted = Assert.IsType<ObjectInspectionSnapshot>(
            await session.InspectObjectAsync(adaptedTarget, false, null, 0, ct, evaluateDeferred: true));
        Assert.Equal(typeof(int[]), Entry(adapted, "Samples").ValueType);
        Assert.Null(await session.OpenInspectorCollectionEditAsync(adaptedTarget, adapted, "Samples", ct));
        Assert.Null(await session.OpenInspectorCollectionEditAsync(rootArray, await CaptureAsync(session, rootArray, ct), "[0]", ct));
    }

    [Theory]
    [InlineData(typeof(bool), "true", "True")]
    [InlineData(typeof(char), "*", "*")]
    [InlineData(typeof(byte), "255", "255")]
    [InlineData(typeof(sbyte), "-128", "-128")]
    [InlineData(typeof(short), "-32768", "-32768")]
    [InlineData(typeof(ushort), "65535", "65535")]
    [InlineData(typeof(int), "-2147483648", "-2147483648")]
    [InlineData(typeof(uint), "4294967295", "4294967295")]
    [InlineData(typeof(long), "-9223372036854775808", "-9223372036854775808")]
    [InlineData(typeof(ulong), "18446744073709551615", "18446744073709551615")]
    [InlineData(typeof(float), "1.25e1", "12.5")]
    [InlineData(typeof(double), "-1.25", "-1.25")]
    [InlineData(typeof(decimal), "1.25", "1.25")]
    public async Task ScalarCorpusUsesInvariantParsingAndTheExactDeclaredElementType(Type type, string input, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-scalar");
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var original = Array.CreateInstance(type, 1);
            var target = ArrayTarget(original);
            var draft = Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorCollectionEditAsync(
                target, await CaptureAsync(session, target, ct), "Samples", ct));
            Assert.False(draft.AllowsNull);
            var result = await session.ApplyInspectorCollectionEditAsync(draft, [input], ct);
            Assert.True(result.Snapshot is not null, result.Error);
            var replacement = Assert.IsAssignableFrom<Array>(target.Properties["Samples"].Value);
            Assert.NotSame(original, replacement);
            Assert.Equal(original.GetType(), replacement.GetType());
            Assert.Equal(expected, Convert.ToString(replacement.GetValue(0), CultureInfo.InvariantCulture));
            Assert.Equal(expected, Assert.Single(Child(result.Snapshot!, "Samples").Children).DisplayValue);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(typeof(bool), "1")]
    [InlineData(typeof(char), "ab")]
    [InlineData(typeof(byte), "256")]
    [InlineData(typeof(uint), "-1")]
    [InlineData(typeof(int), "2147483648")]
    [InlineData(typeof(int), "1 + 2")]
    [InlineData(typeof(int), "0xff")]
    [InlineData(typeof(int), "")]
    [InlineData(typeof(int), null)]
    [InlineData(typeof(float), "NaN")]
    [InlineData(typeof(double), "1.25e999")]
    [InlineData(typeof(decimal), "1,25")]
    public async Task InvalidScalarCorpusIsRejectedAtomically(Type type, string? invalid)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-invalid-scalar");
        var original = Array.CreateInstance(type, 2);
        var target = ArrayTarget(original);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorCollectionEditAsync(
            target, await CaptureAsync(session, target, ct), "Samples", ct));
        var firstEdit = type == typeof(bool) ? "True" : "1";
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, [firstEdit, invalid], ct)).Snapshot);
        Assert.Same(original, target.Properties["Samples"].Value);
        Assert.Equal(Activator.CreateInstance(type), original.GetValue(0));
        Assert.Equal(Activator.CreateInstance(type), original.GetValue(1));
    }

    [Fact]
    public async Task StringDraftDistinguishesNullFromTextWhenGrowingClearingAndRefilling()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-null");
        var original = new string?[] { null, "", "$null", "<null>" };
        var target = ArrayTarget(original);
        var snapshot = await CaptureAsync(session, target, ct);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));
        Assert.True(draft.AllowsNull);
        Assert.Equal(original, draft.Items);
        var overLimit = await session.ApplyInspectorCollectionEditAsync(draft,
            Enumerable.Repeat<string?>("not applied", draft.MaximumItems + 1).ToArray(), ct);
        Assert.Contains("at most", overLimit.Error);
        Assert.Same(original, target.Properties["Samples"].Value);

        var result = await session.ApplyInspectorCollectionEditAsync(draft, ["<null>", "$null", "", null, "extra"], ct);
        Assert.True(result.Snapshot is not null, result.Error);
        Assert.Equal(new string?[] { "<null>", "$null", "", null, "extra" }, Assert.IsType<string[]>(target.Properties["Samples"].Value));
        Assert.Equal("extra", Child(result.Snapshot, "Samples").Children[4].DisplayValue);
        Assert.Equal(new string?[] { null, "", "$null", "<null>" }, original);

        var clearing = await Open(result.Snapshot);
        var cleared = Assert.IsType<ObjectInspectionSnapshot>((await session.ApplyInspectorCollectionEditAsync(clearing, [], ct)).Snapshot);
        Assert.Empty(Assert.IsType<string[]>(target.Properties["Samples"].Value));
        Assert.Empty(Child(cleared, "Samples").Children);
        var refilling = await Open(await CaptureAsync(session, target, ct));
        Assert.Empty(refilling.Items);
        var refilled = await session.ApplyInspectorCollectionEditAsync(refilling, [null, "restored"], ct);
        Assert.NotNull(refilled.Snapshot);
        Assert.Equal(new string?[] { null, "restored" }, Assert.IsType<string[]>(target.Properties["Samples"].Value));
        Assert.Equal(new string?[] { null, "", "$null", "<null>" }, original);

        async Task<InspectorCollectionEditDraft> Open(ObjectInspectionSnapshot current) => Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, current, "Samples", ct));
    }

    [Fact]
    public async Task OpenDoesNotIssueADraftForValuesThatChangedSinceCapture()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-stale-capture");
        var original = new[] { 4, 7 };
        var target = ArrayTarget(original);
        var snapshot = await CaptureAsync(session, target, ct);
        original[1] = 70;

        Assert.Null(await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));
        Assert.Equal("7", Child(snapshot, "Samples").Children[1].DisplayValue);
        var fresh = Assert.IsType<InspectorCollectionEditDraft>(await session.OpenInspectorCollectionEditAsync(
            target, await CaptureAsync(session, target, ct), "Samples", ct));
        Assert.Equal(new[] { "4", "70" }, fresh.Items);
    }

    [Fact]
    public async Task TreatsPastedPowerShellAsLiteralStringDataAndNeverExecutesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-literal");
        const string numericProperty = "Samples.'$(Invoke-PSACollectionWitness)'";
        const string payload = "$(Invoke-PSACollectionWitness)";
        var setup = await RunAsync(session, """
            $global:psaCollectionCommandCalls = 0
            function Invoke-PSACollectionWitness { $global:psaCollectionCommandCalls++; 42 }
            $bag = [pscustomobject]@{
                'Samples.''$(Invoke-PSACollectionWitness)''' = [int[]](4, 7)
                Text = [string[]]@('original', 'keep')
            }
            $bag
            """, ct);
        var target = Assert.IsType<PSObject>(Assert.Single(setup.OutputObjects));
        var original = Assert.IsType<int[]>(target.Properties[numericProperty].Value);
        var snapshot = await CaptureAsync(session, target, ct);

        var numeric = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, numericProperty, ct));
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(numeric, ["10", payload], ct)).Snapshot);
        Assert.Same(original, target.Properties[numericProperty].Value);
        Assert.Equal(new[] { 4, 7 }, original);

        var fresh = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, numericProperty, ct));
        var applied = await session.ApplyInspectorCollectionEditAsync(fresh, ["10", "7"], ct);
        Assert.True(applied.Snapshot is not null, applied.Error);
        Assert.Equal(new[] { 10, 7 }, Assert.IsType<int[]>(target.Properties[numericProperty].Value));
        Assert.Equal("$.'Samples.''$(Invoke-PSACollectionWitness)'''[0]", Child(applied.Snapshot!, numericProperty).Children[0].CapturedPath);

        var text = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, await CaptureAsync(session, target, ct), "Text", ct));
        var textResult = await session.ApplyInspectorCollectionEditAsync(text, [payload, "keep"], ct);
        Assert.True(textResult.Snapshot is not null, textResult.Error);
        Assert.Equal(new[] { payload, "keep" }, Assert.IsType<string[]>(target.Properties["Text"].Value));

        var watchdog = await RunAsync(session, "$global:psaCollectionCommandCalls", ct);
        Assert.Equal(0, Assert.Single(watchdog.OutputObjects));
    }

    [Theory]
    [InlineData("element")]
    [InlineData("order")]
    [InlineData("reference")]
    [InlineData("slot")]
    [InlineData("generation")]
    [InlineData("idle watch")]
    public async Task ApplyRejectsStaleDraftWithoutOverwritingTheCurrentSlot(string change)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("collection-edit-stale");
        var output = await RunAsync(session, SharedArrayScript, ct);
        var target = Assert.IsType<PSObject>(output.OutputObjects[0]);
        var sibling = Assert.IsType<PSObject>(output.OutputObjects[1]);
        var original = Samples(target);
        var snapshot = await CaptureAsync(session, target, ct);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));

        // Managed mutations isolate slot/reference/value checks from pipeline generation.
        switch (change)
        {
            case "element": Samples(sibling)[1] = 70; break;
            case "order": (original[0], original[1]) = (original[1], original[0]); break;
            case "reference": target.Properties["Samples"].Value = original.ToArray(); break;
            case "slot":
                target.Properties.Remove("Samples");
                target.Properties.Add(new PSNoteProperty("Samples", original));
                break;
            case "generation":
                await RunAsync(session, "$null = 1", ct);
                // Wait for the gate, not merely the completed event, without recapturing the selected target.
                await CaptureAsync(session, sibling, ct);
                break;
            case "idle watch":
                var watch = await session.ExecuteWatchExpressionAsync("6 * 7", ct);
                Assert.Empty(watch.Errors);
                Assert.Equal(42, UnwrapScalar(Assert.Single(watch.OutputObjects)));
                break;
        }

        var current = Samples(target);
        var expected = current.ToArray();
        Assert.Equal(new[] { "4", "7", "9" }, draft.Items);
        Assert.Null((await session.ApplyInspectorCollectionEditAsync(draft, ["4", "10", "7"], ct)).Snapshot);
        Assert.Same(current, Samples(target));
        Assert.Equal(expected, current);
        Assert.Same(original, Samples(sibling));
    }

    [Fact]
    public async Task BusyPipelineRejectsOpenAndApplyBeforeItIsReleased()
    {
        var ct = TestContext.Current.CancellationToken;
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("collection-edit-busy");
        var target = Assert.IsType<PSObject>(Assert.Single((await RunAsync(session,
            "[pscustomobject]@{ Samples = [int[]](4, 7, 9) }", ct)).OutputObjects));
        var original = Samples(target);
        var snapshot = await CaptureAsync(session, target, ct);
        var draft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct));
        var reader = await session.ExecuteAsync(new ExecutionRequest(barrier.WaitScript), ct);
        try
        {
            await barrier.WaitUntilReachedAsync(ct);
            Assert.Null(await session.OpenInspectorCollectionEditAsync(target, snapshot, "Samples", ct)
                .WaitAsync(TimeSpan.FromSeconds(3), ct));
            var rejected = await session.ApplyInspectorCollectionEditAsync(draft, ["4", "10", "7"], ct)
                .WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.Null(rejected.Snapshot);
            Assert.Same(original, Samples(target));
        }
        finally
        {
            barrier.Release();
        }

        await foreach (var item in reader.ReadAllAsync(ct))
        {
            Assert.IsNotType<OutputReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
        await CaptureAsync(session, target, ct);
        Assert.Same(original, Samples(target));
        Assert.Equal(new[] { 4, 7, 9 }, original);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenWaitsBehindAnIdleQueryButNotAcrossScriptAdmission(bool admitScript)
    {
        var ct = TestContext.Current.CancellationToken;
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("collection-edit-open-queue");
        var target = ArrayTarget(new[] { 4, 7, 9 });
        var capture = await CaptureAsync(session, target, ct);
        var query = session.ExecuteWatchExpressionAsync("& {\n" + barrier.WaitScript + "\n}", ct);
        Task<InspectorCollectionEditDraft?> pendingOpen;
        Task<ExecutionSummary>? script = null;
        try
        {
            await barrier.WaitUntilReachedAsync(ct);
            pendingOpen = session.OpenInspectorCollectionEditAsync(target, capture, "Samples", ct);
            Assert.False(pendingOpen.IsCompleted);
            if (admitScript)
            {
                script = RunAsync(session, "$null = 42", ct);
            }
        }
        finally
        {
            barrier.Release();
        }

        Assert.Empty((await query).Errors);
        var draft = await pendingOpen.WaitAsync(TimeSpan.FromSeconds(5), ct);
        if (script is not null)
        {
            Assert.Null(draft);
            await script;
        }
        else
        {
            Assert.Equal(new[] { "4", "7", "9" }, Assert.IsType<InspectorCollectionEditDraft>(draft).Items);
        }
        Assert.Equal(new[] { 4, 7, 9 }, Samples(target));
    }

    private static object? UnwrapScalar(object? value) => value is PSObject wrapped ? wrapped.BaseObject : value;

    private static int[] Samples(PSObject target) => Assert.IsType<int[]>(target.Properties["Samples"].Value);

    private static PSObject ArrayTarget(Array array)
    {
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Samples", array));
        return target;
    }

    private static ObjectInspectionEntry Entry(ObjectInspectionSnapshot snapshot, string name) =>
        Assert.Single(snapshot.SummaryEntries, entry => entry.Name == name);

    private static ObjectInspectionNode Child(ObjectInspectionSnapshot snapshot, string name) =>
        Assert.Single(Assert.Single(snapshot.Tree).Children, node => node.Name == name);

    private static async Task<ObjectInspectionSnapshot> CaptureAsync(IPowerShellSession session, object target, CancellationToken ct) =>
        Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(target, false, null, 0, ct));

    private static async Task<ExecutionSummary> RunAsync(IPowerShellSession session, string script, CancellationToken ct)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), ct);
        ExecutionSummary? summary = null;
        await foreach (var item in reader.ReadAllAsync(ct))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                summary = completed.Summary;
            }
        }
        Assert.NotNull(summary);
        Assert.Empty(summary.Errors);
        return summary;
    }

    public sealed class AdaptedArrayOwner
    {
        public int[] Samples { get; set; } = [4, 7];
    }
}
