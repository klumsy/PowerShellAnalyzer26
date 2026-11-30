using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BufferDefinitionTests
{
    private const string Name = "Get-BufferWidget";
    private const string Declaration = "function " + Name + " { throw 'Must not run' }";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Declaration + "\r\nget-bufferwidget | Out-Null", "get-bufferwidget")]
    [InlineData("filter " + Name + " {}\n1..3 | " + Name, Name)]
    [InlineData("function Test-Outer {\n    " + Declaration + "\n    " + Name + "\n}", Name)]
    [InlineData(Declaration + "\nif ($true) { " + Name + " }", Name)]
    [InlineData(Declaration + "\n$(" + Name + ")", Name)]
    [InlineData(Declaration + "\n" + Name + " -Example,", Name)]
    [InlineData(Declaration + "\nGet-Item Function:" + Name + " | Out-Null\n" + Name, Name)]
    public void ResolvesTheExactEarlierDeclarationInTheCallScope(string source, string invocation)
    {
        var use = source.LastIndexOf(invocation, StringComparison.Ordinal);
        var location = Assert.IsType<BufferDefinitionLocation>(BufferDefinitionResolver.Resolve(source, use + 2, null, Token));
        Assert.Equal(Name, location.Name);
        Assert.Equal(source.IndexOf(Name, StringComparison.Ordinal), location.NameOffset);
        Assert.Null(location.ImportWitness);
    }

    [Theory]
    [InlineData(Name + "\n" + Declaration, Name)]
    [InlineData(Declaration + "\nfunction GET-BUFFERWIDGET {}\n" + Name, Name)]
    [InlineData("if ($true) { " + Declaration + " }\n" + Name, Name)]
    [InlineData("function Test-Outer { " + Declaration + " }\n" + Name, Name)]
    [InlineData(Declaration + "\nfunction Test-Outer { " + Name + " }", Name)]
    [InlineData(Declaration + "\n& { " + Name + " }", Name)]
    [InlineData(Declaration + "\nfunction global:Get-BufferWidget {}\n" + Name, Name)]
    [InlineData(Declaration + "\n. $runtimeScript\n" + Name, Name)]
    [InlineData(Declaration + "\nMicrosoft.PowerShell.Utility\\Set-Alias " + Name + " Get-Item\n" + Name, Name)]
    [InlineData(Declaration + "\nSet-Item Function:" + Name + " {}\n" + Name, Name)]
    [InlineData(Declaration + "\n$function:" + Name + " = {}\n" + Name, Name)]
    [InlineData(Declaration + "\n${function:" + Name + "} = {}\n" + Name, Name)]
    [InlineData(Declaration + "\nImport-Module DraftAliasEmitter\n" + Name, Name)]
    [InlineData(Declaration + "\nWrite-Output " + Name, Name)]
    [InlineData(Declaration + "\n# " + Name, Name)]
    [InlineData(Declaration + "\n\"$(" + Name + ")\"", Name)]
    [InlineData(Declaration + "\n& '" + Name + "'", Name)]
    [InlineData(Declaration + "\nUnknownModule\\" + Name, Name)]
    [InlineData("#requires -Modules MissingTestModule\n" + Declaration + "\n" + Name, Name)]
    public void DeclinesAmbiguousUnsafeOrNonCommandTargets(string source, string invocation)
    {
        var use = source.IndexOf(invocation, StringComparison.Ordinal);
        if (!source.StartsWith(Name + "\n", StringComparison.Ordinal))
        {
            use = source.LastIndexOf(invocation, StringComparison.Ordinal);
        }
        Assert.True(BufferDefinitionResolver.Resolve(source, use + 2, null, Token) is null, source);
    }

    [Fact]
    public async Task LoadedAliasButNotAnOlderFunctionOrCmdletBlocksTheDraftWithoutLookupHooks()
    {
        await using var session = new PowerShellSession("buffer-definition-precedence");
        const string source = Declaration + "\n" + Name;
        var caret = source.LastIndexOf(Name, StringComparison.Ordinal) + 2;
        var calls = 0;
        EventHandler<CommandLookupEventArgs> callback = (_, args) =>
        {
            if (args.CommandName.Equals(Name, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref calls);
            }
        };
        var commands = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        commands.PreCommandLookupAction = callback;
        commands.PostCommandLookupAction = callback;
        commands.CommandNotFoundAction = callback;
        await RunAsync($"function {Name} {{ 'older' }}; Write-Output loaded | Out-Null");
        Assert.NotNull(await session.GetBufferDefinitionAsync(source, caret, cancellationToken: Token));
        const string cmdletSource = "function Write-Output {}\nWrite-Output sample";
        Assert.NotNull(await session.GetBufferDefinitionAsync(cmdletSource, cmdletSource.LastIndexOf("Write-Output", StringComparison.Ordinal),
            cancellationToken: Token));
        await RunAsync($"Set-Alias {Name} MissingBufferAliasTarget");
        Assert.Null(await session.GetBufferDefinitionAsync(source, caret, cancellationToken: Token));
        Assert.Equal(0, calls);

        async Task RunAsync(string script)
        {
            var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
            await foreach (var item in events.ReadAllAsync(Token))
            {
                Assert.IsNotType<ErrorReceivedEvent>(item);
            }
        }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Write-Output 'prepared' | Out-Null\n", " | Out-Null")]
    public async Task LocalWinnerAfterVerifiedLiteralImportsRetainsDiskWitness(string prefix, string suffix)
    {
        using var files = new DotSourcedDefinitionFiles();
        File.WriteAllText(files.Helper, files.DirtyHelper);
        var source = ". \"$PSScriptRoot/Helpers.ps1\"\nfilter Get-WorkspaceWidget {}\n" + prefix + "Get-WorkspaceWidget" + suffix;
        var request = files.Request(source) with { OpenScripts = [] };
        await using var session = new PowerShellSession("buffer-definition-prologue");
        var result = Assert.IsType<BufferDefinitionLocation>(await session.GetBufferDefinitionAsync(source, request.CaretOffset, request, Token));
        Assert.Equal(source.IndexOf(DotSourcedDefinitionFiles.Command, StringComparison.Ordinal), result.NameOffset);
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request, Token));
        Assert.NotNull(result.ImportWitness);
        Assert.True(await result.ImportWitness.IsCurrentAsync(Token));
        File.WriteAllText(files.Helper, "Set-Alias Get-WorkspaceWidget Get-Item");
        Assert.False(await result.ImportWitness.IsCurrentAsync(Token));
        Assert.Null(await session.GetBufferDefinitionAsync(source, request.CaretOffset, request, Token));
    }
}
