using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class XmlMemberCompletionTests
{
    internal const string Xml = """
        <fleet xmlns:s="urn:survey" revision="2">
          <s:relay station-id="north"><LatencyMs>41</LatencyMs></s:relay>
          <s:relay station-id="east"><Traffic><PeakMbps>112</PeakMbps></Traffic></s:relay>
        </fleet>
        """;

    internal static string Draft(string target = "$inventory = [xml]") => target + " @'\n" + Xml + "\n'@\n";

    [Theory]
    [InlineData("$inventory.fl^Old # keep", "fleet", "fleet", "flOld")]
    [InlineData("$inventory.fleet.rev^", "revision", "revision", "rev")]
    [InlineData("$inventory.fleet.relay[0].sta^Old", "station-id", "'station-id'", "staOld")]
    [InlineData("$inventory.fleet.relay[1].Traffic.Pea^Old", "PeakMbps", "PeakMbps", "PeaOld")]
    [InlineData("$inventory.fleet.relay[1].Traffic.^", "PeakMbps", "PeakMbps", "")]
    [InlineData("$inventory.fleet.relay[0]?.'sta^Old'", "station-id", "'station-id'", "'staOld'")]
    public async Task CompletesAdaptedPropertiesAtExactSpansOnBothSurfaces(string query, string name, string insertion, string replaced)
    {
        var (source, caret) = Unmark(Draft() + query);
        await using var session = new PowerShellSession("XML completion");
        var token = TestContext.Current.CancellationToken;
        foreach (var rows in new[] { await session.CompleteEditorAsync(source, caret, token), await session.CompleteAsync(source, caret, token) })
        {
            var row = Assert.Single(rows, row => row.ListItemText == name);
            Assert.Equal((CompletionKind.Property, insertion, replaced),
                (row.Kind, row.CompletionText, source.Substring(row.ReplacementIndex, row.ReplacementLength)));
            Assert.StartsWith("XML ", row.ToolTip);
            Assert.NotNull(row.SourceDiskWitness);
        }
    }

    [Theory]
    [InlineData("\"$PSScriptRoot/fleet [dev].xml\"")]
    [InlineData("(Join-Path $PSScriptRoot 'fleet [dev].xml')")]
    public async Task TypedAssignmentAndFileUseRealPowerShellMemberRules(string fileArgument)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var path = Path.Combine(files.Root, "fleet [dev].xml");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(path, Xml, token);
        var input = $"[xml]$inventory = (Get-Content -Raw -LiteralPath {fileArgument})\n";
        var request = files.Request(input + "$inventory.fleet.relay[1].Traffic.Pe^Old");
        await using var session = new PowerShellSession("XML file completion", objectInspection: null, preloadBundledManagement: true);
        var row = Assert.Single(await session.CompleteEditorAsync(request, token),
            row => row.ListItemText == "PeakMbps");
        Assert.Contains("fleet [dev].xml", row.ToolTip);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        var accepted = request.Caller.Text.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        await File.WriteAllTextAsync(files.CallerPath, accepted + "\n$inventory.fleet.relay[0].'station-id'", token);
        Assert.Equal(new object[] { "112", "north" }, (await RunAsync(session,
            "& '" + files.CallerPath.Replace("'", "''", StringComparison.Ordinal) + "'", token)).Summary.OutputObjects);
        await File.WriteAllTextAsync(path, Xml.Replace("PeakMbps", "PeakKbps", StringComparison.Ordinal), token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
    }

    [Fact]
    public async Task NamespaceAndProcessingNodesKeepTheirNativeIndexInANameCollision()
    {
        const string declaration = """$doc = [xml] '<fleet xmlns:relay="urn:test"><?relay diagnostic?><relay station-id="A"/></fleet>'; """;
        var (text, caret) = Unmark(declaration + "$doc.fleet.relay[2].sta^Old");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("XML heterogeneous members");
        var row = Assert.Single(await session.CompleteEditorAsync(text, caret, token), IsXml);
        Assert.Equal("'station-id'", row.CompletionText);
        Assert.Equal("A", Assert.Single((await RunAsync(session, declaration + "$doc.fleet.relay[2].'station-id'", token)).Summary.OutputObjects));
    }

    [Fact]
    public async Task BothShippedDemoRegionsCompleteBeforeEitherRuns()
    {
        var workspace = Path.Combine(TestPaths.FindRepoRoot(), "scripts");
        var path = Path.Combine(workspace, "66zo-Xml-Member-IntelliSense-Demo.ps1");
        var token = TestContext.Current.CancellationToken;
        var source = await File.ReadAllTextAsync(path, token);
        await using var session = new PowerShellSession("XML demo", objectInspection: null, preloadBundledManagement: true);
        foreach (var (receiver, spelling) in new[] { ("$fleet.inventory.relay[1].Traffic.", "PeakMbps"),
            ("$draftFleet.inventory.relay[0].", "'station-id'") })
        {
            var start = source.IndexOf(receiver + spelling, StringComparison.Ordinal);
            Assert.True(start >= 0);
            var request = new WorkspaceCompletionRequest(workspace, new(path, source, 0),
                start + receiver.Length + 4, []);
            var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsXml);
            Assert.Equal(spelling, row.CompletionText);
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        }
        Assert.Equal(new object[] { "112", "north" }, (await RunAsync(session,
            "& '" + path.Replace("'", "''", StringComparison.Ordinal) + "'", token)).Summary.OutputObjects);
    }

    [Theory]
    [InlineData("$inventory.fleet.relay[2].Tra^")]
    [InlineData("$inventory.fleet.relay[$unknown].Tra^")]
    [InlineData("$inventory.fleet.relay.Tra^")]
    [InlineData("$inventory.fleet.relay[0].LatencyMs.Le^")]
    [InlineData("$inventory = $changed; $inventory.fl^")]
    [InlineData("$inventory.fleet.relay[0].InnerXml = '<new />'; $inventory.fl^")]
    public async Task DoesNotGuessAfterUnknownMutationOrAccess(string query)
    {
        await using var session = new PowerShellSession("XML boundaries");
        var (text, caret) = Unmark(Draft() + query);
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, TestContext.Current.CancellationToken), IsXml);
    }

    [Theory]
    [InlineData("$inventory = [xml] '<!DOCTYPE fleet [<!ENTITY external SYSTEM \"file:///psa-test-not-read.xml\">]><fleet property=\"&external;\"/>'")]
    [InlineData("$inventory = [xml] '<fleet broken>'")]
    [InlineData("$inventory = [xml] \"<fleet prop='$($global:psaXmlRan = 1)'/>\"")]
    public async Task DoesNotInferFromDtdMalformedOrInterpolatedInput(string draft)
    {
        await using var session = new PowerShellSession("XML untrusted shape");
        var token = TestContext.Current.CancellationToken;
        var (text, caret) = Unmark(draft + "\n$inventory.fl^");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, token), IsXml);
        Assert.Equal(false, Assert.Single((await RunAsync(session, "[bool]$global:psaXmlRan", token)).Summary.OutputObjects));
    }

    [Theory]
    [InlineData("$global:inventory = 42")]
    [InlineData("Update-TypeData -TypeName 'System.Xml.XmlElement' -MemberType NoteProperty -MemberName Traffic -Value 'shadow' -Force")]
    public async Task RechecksLiveReceiverAndAdaptedMemberBinding(string change)
    {
        await using var session = new PowerShellSession("XML binding witness");
        var token = TestContext.Current.CancellationToken;
        var (text, caret) = Unmark(Draft() + "$inventory.fleet.relay[1].Traffic.Pe^");
        var row = Assert.Single(await session.CompleteEditorAsync(text, caret, token), IsXml);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        await RunAsync(session, change, token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, token), IsXml);
    }

    [Fact]
    public async Task FileWitnessDoesNotRetainAShadowedReader()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(files.Root, "fleet.xml"), Xml, token);
        var request = files.Request("([xml](Get-Content -Raw -LiteralPath \"$PSScriptRoot/fleet.xml\")).fl^Old");
        await using var session = new PowerShellSession("XML reader witness", objectInspection: null, preloadBundledManagement: true);
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsXml);
        await RunAsync(session, "function Get-Content { $global:psaXmlRan = 1; throw 'Must not be called' }", token);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), IsXml);
        Assert.Equal(false, Assert.Single((await RunAsync(session, "[bool]$global:psaXmlRan", token)).Summary.OutputObjects));
    }

    [Theory]
    [InlineData("$PSScriptRoot = '/tmp'; ")]
    [InlineData("function Join-Path { throw 'never execute' }; ")]
    [InlineData("Set-Alias Join-Path Write-Output; ")]
    public async Task AJoinedXmlReaderDoesNotGuessPastDraftBindingChanges(string prefix)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(files.Root, "fleet.xml"), Xml, token);
        await using var session = new PowerShellSession("XML joined reader", objectInspection: null, preloadBundledManagement: true);
        const string read = "([xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'fleet.xml'))).fl^Old";
        Assert.Single(await session.CompleteEditorAsync(files.Request(read), token), IsXml);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(prefix + read), token), IsXml);
    }

    private static bool IsXml(CompletionItem row) => row.ToolTip.StartsWith("XML ", StringComparison.Ordinal);

    private static async Task<ExecutionCompletedEvent> RunAsync(PowerShellSession session, string source, CancellationToken token)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(source), token);
        ExecutionCompletedEvent? result = null;
        await foreach (var evt in events.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(evt);
            result = evt as ExecutionCompletedEvent ?? result;
        }
        return Assert.IsType<ExecutionCompletedEvent>(result);
    }

    internal static (string Source, int Caret) Unmark(string marked) => (marked.Remove(marked.IndexOf('^'), 1), marked.IndexOf('^'));
}
