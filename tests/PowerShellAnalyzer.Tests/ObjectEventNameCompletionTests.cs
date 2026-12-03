using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ObjectEventNameCompletionTests
{
    internal const string Collection = "[System.Collections.ObjectModel.ObservableCollection[string]]";
    internal const string Setup = "$source = " + Collection + "::new()";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Setup + "\nRegister-ObjectEvent -InputObject $source -EventName Col^lectionTypo | Out-Null", "CollectionChanged", "CollectionTypo")]
    [InlineData(Setup + "; Register-ObjectEvent $source 'Col^lectionTypo' -SourceIdentifier demo", "'CollectionChanged'", "'CollectionTypo'")]
    [InlineData(Setup + "\nRegister-ObjectEvent -EventName:\"Col^lectionTypo\" -InputObject $source", "\"CollectionChanged\"", "\"CollectionTypo\"")]
    [InlineData(Setup + "\nRegister-ObjectEvent -EventName ^ -InputObject $source", "CollectionChanged", "")]
    [InlineData(Setup + "\nRegister-ObjectEvent -EventName:^ -InputObject $source", "CollectionChanged", "")]
    [InlineData("Register-ObjectEvent ([Console]) Can^celTypo", "CancelKeyPress", "CancelTypo")]
    [InlineData("Register-ObjectEvent -InputObject ([System.Timers.Timer]::new(100)) -EventName Ela^psedTypo", "Elapsed", "ElapsedTypo")]
    public async Task BothSurfacesReplaceTheWholeValueAndPreserveItsSurroundings(string marked, string insertion, string oldValue)
    {
        await using var session = new PowerShellSession("object-event-name");
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var name = insertion.Trim('\'', '"');
        foreach (var items in new[] { await session.CompleteEditorAsync(source, caret, Token), await session.CompleteAsync(source, caret, Token) })
        {
            Assert.All(items, item => Assert.Equal(CompletionKind.ParameterValue, item.Kind));
            var candidate = Assert.Single(items, item => item.ListItemText == name);
            Assert.Equal(insertion, candidate.CompletionText);
            Assert.Contains(".NET event", candidate.ToolTip);
            Assert.NotNull(candidate.SourceDiskWitness);
            var start = oldValue.Length == 0 ? caret : source.IndexOf(oldValue, StringComparison.Ordinal);
            Assert.Equal((start, oldValue.Length), (candidate.ReplacementIndex, candidate.ReplacementLength));
        }
        await RunAsync(session, "if (Get-Variable source -ErrorAction Ignore) { throw 'Completion ran the draft' }");
    }

    [Fact]
    public async Task AcceptedEventNameRegistersAgainstTheLiveObjectAndStaleWitnessesFail()
    {
        await using var session = new PowerShellSession("object-event-live");
        await RunAsync(session, "$global:source = " + Collection + "::new(); Set-Alias -Name Watch-Demo -Value Register-ObjectEvent");
        const string prefix = "Watch-Demo -InputObject $source -EventName ";
        const string suffix = " -SourceIdentifier PsaCompletionTest";
        var draft = prefix + "CollectionTypo" + suffix;
        var item = Assert.Single(await session.CompleteEditorAsync(draft, prefix.Length + 3, Token));
        var witness = Assert.IsAssignableFrom<IDefinitionDiskWitness>(item.SourceDiskWitness);
        Assert.True(await witness.IsCurrentAsync(Token));
        var accepted = draft.Remove(item.ReplacementIndex, item.ReplacementLength).Insert(item.ReplacementIndex, item.CompletionText);
        await RunAsync(session, accepted + "\ntry {\n" +
            "  if ((Get-EventSubscriber -SourceIdentifier PsaCompletionTest).EventName -ne 'CollectionChanged') { throw 'Wrong event' }\n" +
            "} finally { Unregister-Event -SourceIdentifier PsaCompletionTest }");
        await RunAsync(session, "$global:source = [System.Timers.Timer]::new()");
        Assert.False(await witness.IsCurrentAsync(Token));
        await RunAsync(session, "$global:source = " + Collection + "::new(); Set-Alias -Name Watch-Demo -Value Get-Event");
        Assert.False(await witness.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData(Setup + "\nRegister-ObjectEvent $source -EventName CollectionChanged -SourceIdentifier Col^")]
    [InlineData(Setup + "\nRegister-ObjectEvent $source -EventName Col^ @options")]
    [InlineData(Setup + "\nfunction Register-ObjectEvent { param($InputObject, $EventName) }; Register-ObjectEvent $source -EventName Col^")]
    [InlineData(Setup + "\nSet-Variable source 3; Register-ObjectEvent $source -EventName Col^")]
    [InlineData(Setup + "\n& 'Register-ObjectEvent' $source -EventName Col^")]
    [InlineData("Register-ObjectEvent $unknown -EventName Col^")]
    [InlineData("Register-ObjectEvent ([Console]) Out^")]
    public async Task DoesNotGuessOnAnUnprovenBindingOrOutsideTheEventSlot(string marked)
    {
        await using var session = new PowerShellSession("object-event-bounds");
        var caret = marked.IndexOf('^');
        var items = await session.CompleteEditorAsync(marked.Remove(caret, 1), caret, Token);
        Assert.DoesNotContain(items, candidate => candidate.ToolTip?.StartsWith(".NET event on ", StringComparison.Ordinal) == true);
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
