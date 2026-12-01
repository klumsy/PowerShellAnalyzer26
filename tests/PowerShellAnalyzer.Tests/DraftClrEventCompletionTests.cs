using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DraftClrEventCompletionTests
{
    private const string Collection = "[System.Collections.ObjectModel.ObservableCollection[string]]";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("$source = " + Collection + "::new($($global:probe++; 'not evaluated'))\n$source.Col^lectionTypo | Out-Null", "Col", "lectionTypo")]
    [InlineData(Collection + "$source = $(throw 'never run'); ${source}?.Col^", "Col", "")]
    [InlineData("param(" + Collection + "$source)\n$source.Col^", "Col", "")]
    [InlineData("function Read-Relay(" + Collection + "$source) { ($source)?.Col^ }", "Col", "")]
    [InlineData("(" + Collection + "$null).Col^", "Col", "")]
    [InlineData("$source = " + Collection + "::new(); $source.^ | Out-Null", "", "")]
    public async Task SuppliesAnEventWithoutRunningTheDraftOrChangingNativeCandidates(string marked, string prefix, string oldSuffix)
    {
        await using var session = new PowerShellSession("draft-event-members");
        await RunAsync(session, "$global:probe = 0");
        var caret = marked.IndexOf('^');
        var draft = marked.Remove(caret, 1);
        var native = await session.CompleteAsync(draft, caret, Token);
        Assert.DoesNotContain(native, row => row.ListItemText == "CollectionChanged");
        var result = await session.CompleteEditorAsync(draft, caret, Token);
        var item = Assert.Single(result, row => row.Kind == CompletionKind.Event);
        Assert.Equal(native, result.Take(native.Count));
        Assert.Equal("CollectionChanged", item.CompletionText);
        Assert.Equal("CollectionChanged", item.ListItemText);
        Assert.StartsWith("Editor draft | .NET event", item.ToolTip);
        Assert.Contains("ObservableCollection[string]", item.ToolTip);
        Assert.Equal((caret - prefix.Length, prefix.Length + oldSuffix.Length), (item.ReplacementIndex, item.ReplacementLength));
        await RunAsync(session, "if ($global:probe -ne 0) { throw 'Completion ran the initializer' }");
    }

    [Fact]
    public async Task StaysWithNativeResultsWhenTheReceiverIsLiveOrTheDraftScopeIsUnproven()
    {
        await using var session = new PowerShellSession("draft-event-boundaries");
        await RunAsync(session, "$global:liveTimer = [System.Timers.Timer]::new(); $global:liveCollection = " + Collection + "::new()");
        foreach (var marked in new[]
        {
            "$liveTimer = " + Collection + "::new(); $liveTimer.Col^",
            "$liveCollection.Col^",
            "if ($true) { $source = " + Collection + "::new() }; $source.Col^",
            "$source = " + Collection + "::new(); function Invoke-Nested { $source.Col^ }",
            "$source = " + Collection + "::new(); Set-Variable source 3; $source.Col^",
            "$source = " + Collection + "::new(); $source?.Col^", // ? is part of this variable's name.
            "$source = " + Collection + "::new(); '$source.Col^'",
            "$source = " + Collection + "::new(); # $source.Col^",
            "$source = " + Collection + "::new(); $source.Col^lectionChanged()",
            "$source = " + Collection + "::new(); $source[0].Col^"
        })
        {
            var caret = marked.IndexOf('^');
            var draft = marked.Remove(caret, 1);
            var native = await session.CompleteAsync(draft, caret, Token);
            Assert.Equal(native, await session.CompleteEditorAsync(draft, caret, Token));
        }

        const string typed = Collection + "$liveTimer = $null; $liveTimer.Col";
        Assert.Contains(await session.CompleteEditorAsync(typed, typed.Length, Token), item =>
            item is { Kind: CompletionKind.Event, CompletionText: "CollectionChanged" });
        await RunAsync(session, "if ($liveTimer -isnot [System.Timers.Timer]) { throw 'A completion changed the live value' }");
    }

    private static async Task RunAsync(PowerShellSession session, string source)
    {
        var stream = await session.ExecuteAsync(new ExecutionRequest(source), Token);
        await foreach (var item in stream.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }
}
