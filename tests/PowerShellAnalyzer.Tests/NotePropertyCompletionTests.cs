using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NotePropertyCompletionTests
{
    internal const string Setup = "$relay = [pscustomobject]@{ Station = 'Alder Dock' }";
    internal const string Mutation = "$relay | Add-Member -NotePropertyMembers @{ Signal = [pscustomobject]@{ 'Signal Strength' = -38 } }";

    [Theory]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyName 'Signal Label' -NotePropertyValue 5 -PassThru).Sig^Old", "SigOld", "'Signal Label'")]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyMembers ([ordered]@{ Signal = @{ 'Signal Strength' = -38 } }) -PassThru).Signal['Sig^Old']", "'SigOld'", "'Signal Strength'")]
    [InlineData("([pscustomobject]@{ A = 1 } | Add-Member -MemberType NoteProperty -Name Stats -Value @([pscustomobject]@{ Sample = 23 }) -PassThru).Stats[0].Sam^Old", "SamOld", "Sample")]
    [InlineData("([pscustomobject]@{ Label = 1 } | Add-Member NoteProperty Label @{ 'Signal Strength' = 5 } -Force:$true -PassThru:$true).Label.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData(Setup + "\n" + Mutation + "\n$relay.Signal.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData(Setup + "\n" + Mutation + "\n$relay.Signal.^", "", "'Signal Strength'")]
    [InlineData(Setup + "\nAdd-Member -InputObject:$relay -NotePropertyName Status -NotePropertyValue $null\n$relay.Sta^Old", "StaOld", "Status")]
    [InlineData(Setup + "\n" + Mutation + "\nAdd-Member -InputObject $relay -NotePropertyName Status -NotePropertyValue 'Good'\n$relay | Select-Object -Property Sta^Old", "StaOld", "Status")]
    [InlineData(Setup + "\n($relay | Add-Member -NotePropertyName Zone -NotePropertyValue North -PassThru).Zo^Old", "ZoOld", "Zone")]
    [InlineData("$relay = [pscustomobject]@{ Station = 'Alder Dock' } | Add-Member -NotePropertyName Stage -NotePropertyValue 1 -PassThru\n" + Mutation + "\n$relay.Signal.Sig^Old", "SigOld", "'Signal Strength'")]
    [InlineData("function Get-Relay { [pscustomobject]@{ Station = 'Alder' }; [pscustomobject]@{ Station = 'Briar' } }; (Get-Relay | Add-Member -NotePropertyName Score -NotePropertyValue 42 -PassThru)[1].Sco^Old", "ScoOld", "Score")]
    [InlineData("('[{\"Station\":\"Alder\"},{\"Station\":\"Briar\"}]' | ConvertFrom-Json | Where-Object Station -Like '*' | Sort-Object Station | Select-Object -First 1 | Add-Member -NotePropertyName Score -NotePropertyValue 42 -PassThru).Sco^Old", "ScoOld", "Score")]
    [InlineData(Setup + "\n" + Mutation + "\nforeach ($item in $relay) { $item.Signal.Sig^Old }", "SigOld", "'Signal Strength'")]
    public async Task CompletesStoredNotesInEditorAndReplWithoutExecution(string marked, string before, string after)
    {
        await using var session = new PowerShellSession("note-property-completion");
        var (source, caret) = Unmark(marked);
        foreach (var mode in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            var row = Assert.Single(mode, item => IsNote(item) && item.CompletionText == after);
            Assert.Equal(before, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("relay"));
    }

    [Theory]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyName Status -NotePropertyValue 5).Sta^Old")]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyName Status -NotePropertyValue 5 -PassThru:$false).Sta^Old")]
    [InlineData("([pscustomobject]@{ Status = 1 } | Add-Member -NotePropertyName STATUS -NotePropertyValue 5 -PassThru).Sta^Old")]
    [InlineData("([pscustomobject]@{ Status = 1 } | Add-Member -NotePropertyName STATUS -NotePropertyValue 5 -Force:$false -PassThru).Sta^Old")]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyName ToString -NotePropertyValue 5 -PassThru).ToS^Old")]
    [InlineData("([pscustomobject]@{} | Add-Member -InputObject $other -NotePropertyName Status -NotePropertyValue 5 -PassThru).Sta^Old")]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyName Status -NotePropertyValue (Get-UnsafeValue) -PassThru).Sta^Old")]
    [InlineData("([pscustomobject]@{} | Add-Member ScriptProperty Status { Get-UnsafeValue } -PassThru).Sta^Old")]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyName PSTypeName -NotePropertyValue 5 -PassThru).PST^Old")]
    [InlineData("([pscustomobject]@{} | Add-Member -NotePropertyName Status -NotePropertyValue 5 -PassThru -TypeName AnotherType).Sta^Old")]
    [InlineData("('{\"Station\":\"Alder\"}' | ConvertFrom-Json -AsHashtable | Add-Member -NotePropertyName Status -NotePropertyValue 5 -PassThru).Sta^Old")]
    [InlineData("('[{\"Station\":\"Alder\"},{\"Station\":\"Briar\"}]' | ConvertFrom-Json | Select-Object -First 1 | Add-Member -NotePropertyName Score -NotePropertyValue 42 -PassThru)[1].Sco^Old")]
    [InlineData("('[{\"Station\":\"Alder\"},{\"Station\":\"Briar\",\"Score\":0}]' | ConvertFrom-Json | Where-Object Station -Like '*' | Add-Member -NotePropertyName Score -NotePropertyValue 42 -PassThru)[0].Sco^Old")]
    [InlineData(Setup + "\n" + Mutation + "\n$relay = [pscustomobject]@{ Other = 1 }\n$relay.Signal.Sig^Old")]
    [InlineData(Setup + "\n" + Mutation + "\n$relay.Signal = $null\n$relay.Signal.Sig^Old")]
    [InlineData(Setup + "\n" + Mutation + "\nSet-Variable relay $null\n$relay.Signal.Sig^Old")]
    [InlineData(Setup + "\n$other | Add-Member -NotePropertyName Status -NotePropertyValue 'Good'\n$relay.Sta^Old")]
    [InlineData(Setup + "\nfunction Add-Member {}\n" + Mutation + "\n$relay.Signal.Sig^Old")]
    public async Task DoesNotInferUnsupportedOrReboundRecords(string marked)
    {
        await using var session = new PowerShellSession("note-property-no-proof");
        var (source, caret) = Unmark(marked);
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsNote);
        Assert.DoesNotContain(await session.CompleteAsync(source, caret, Token), IsNote);
    }

    [Theory]
    [InlineData("function Add-Member { throw 'must not run' }")]
    [InlineData("$relay = [pscustomobject]@{ Old = 1 }")]
    [InlineData("$PSDefaultParameterValues['Add-Member:Force'] = $true")]
    [InlineData("Update-TypeData -TypeName System.Management.Automation.PSCustomObject -MemberName Signal -MemberType ScriptProperty -Value { throw 'must not read' }")]
    public async Task RetiresAQueuedCandidateOnLiveBindingOrTypeDataChange(string change)
    {
        await using var session = new PowerShellSession("note-property-revalidate");
        var (source, caret) = Unmark(Setup + "\n" + Mutation + "\n$relay.Signal.Sig^Old");
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), IsNote);
        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, Token), IsNote);
    }

    [Theory]
    [InlineData(Setup + "\n" + Mutation + "\n$relay.Signal.Sig^Old", -38)]
    [InlineData("([pscustomobject]@{ Signal = 'old' } | Add-Member NoteProperty Signal @{ 'Signal Strength' = -61 } -Force -PassThru).Signal.Sig^Old", -61)]
    [InlineData("([pscustomobject]@{} | Add-Member NoteProperty ToString @{ 'Signal Strength' = -42 } -Force -PassThru).ToString.Sig^Old", -42)]
    public async Task NativePowerShellEvaluatesTheAcceptedMember(string marked, int expected)
    {
        await using var session = new PowerShellSession("note-property-native");
        var (source, caret) = Unmark(marked);
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, Token), IsNote);
        var accepted = source.Remove(row.ReplacementIndex, row.ReplacementLength).Insert(row.ReplacementIndex, row.CompletionText);
        var output = Assert.Single(await ExecuteAsync(session, accepted));
        Assert.Equal(expected, PSObject.AsPSObject(output!).BaseObject);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletionKeepsTheUnopenedModuleOrSavedJsonWitness(bool json)
    {
        using var files = new WorkspaceModuleCompletionTests.Files("[relay]");
        var producer = json ? "Get-Content -LiteralPath \"$PSScriptRoot/relay.json\" -Raw | ConvertFrom-Json" : "Get-RelayReading";
        var path = json ? Path.Combine(files.Root, "relay.json") : files.ModulePath;
        var text = json ? "{\"Station\":\"Alder Dock\"}" :
            "function Get-RelayReading { [pscustomobject]@{ Station = 'Alder Dock' } }; Export-ModuleMember -Function Get-RelayReading";
        await File.WriteAllTextAsync(path, text, Token);
        var request = files.Request((json ? "" : "Import-Module \"$PSScriptRoot/Route.psm1\"\n") +
            "(" + producer + " | Add-Member -NotePropertyName Score -NotePropertyValue 42 -PassThru).Sco^Old");
        await using var session = new PowerShellSession("note-property-workspace", objectInspection: null, preloadBundledManagement: true);
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsNote);
        Assert.Equal("Score", row.CompletionText);
        Assert.Empty(await ExecuteAsync(session, "Get-Module -Name Route"));
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await File.WriteAllTextAsync(path, text + " ", Token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, Token));
    }

    internal static bool IsNote(CompletionItem item) => item.ToolTip.StartsWith("Note property output:", StringComparison.Ordinal);

    private static (string, int) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string text)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(text), Token);
        await foreach (var evt in events.ReadAllAsync(Token))
        {
            Assert.True(evt is not ErrorReceivedEvent, evt is ErrorReceivedEvent error ? error.Text : null);
            if (evt is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not complete.");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
