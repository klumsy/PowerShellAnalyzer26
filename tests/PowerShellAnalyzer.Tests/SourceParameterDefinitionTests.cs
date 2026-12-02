using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceParameterDefinitionTests
{
    [Theory]
    [InlineData("-TIMEOUT 8", "TIMEOUT")]
    [InlineData("-delay:8", "delay")]
    [InlineData("-route:data", "route")]
    public async Task ExactNamesAndLiteralAliasesNavigateToTheParameterToken(string flag, string spelling)
    {
        const string declaration = """
            function Send-Relay {
                [CmdletBinding(SupportsShouldProcess)]
                param(
                    [Alias('Delay', 'Route')][ValidateRange(1, 90)][int] $Timeout = 7
                )
            }
            """;
        var source = declaration + "\nSend-Relay " + flag;
        var invocation = source.LastIndexOf("Send-Relay", StringComparison.Ordinal);
        var variable = source.IndexOf("$Timeout", StringComparison.Ordinal);
        var use = await FindUseAsync(source, source.LastIndexOf(flag, StringComparison.Ordinal) + 2);
        Assert.Equal(new SourceParameterUse(spelling, invocation), use);
        Assert.Equal(new SourceParameterDeclaration("-Timeout", variable),
            await FindDeclarationAsync(source, use!, source.IndexOf("Send-Relay", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Send-Relay -Ti 8")]
    [InlineData("Send-Relay -Verbose")]
    public async Task AbbreviationsAndImplicitCommonParametersDoNotGuessADeclaration(string call)
    {
        const string declaration = "function Send-Relay { [CmdletBinding()] param($Timeout) }";
        var source = declaration + "\n" + call;
        var use = Assert.IsType<SourceParameterUse>(await FindUseAsync(source, source.LastIndexOf('-') + 1));
        Assert.Null(await FindDeclarationAsync(source, use, source.IndexOf("Send-Relay", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Send-Relay '-Timeout'")]
    [InlineData("# Send-Relay -Timeout")]
    [InlineData("& $command -Timeout 5")]
    [InlineData("Send-Relay -- -Timeout 5")]
    public async Task FlagsInCommentsStringsAndDynamicInvocationsAreNotTreatedAsParameters(string source)
    {
        Assert.Null(await FindUseAsync(source, source.IndexOf("-Timeout", StringComparison.Ordinal) + 2));
    }

    [Theory]
    [InlineData("'delay'", false)]
    [InlineData("Delay", false)]
    [InlineData("'delay'", true)]
    public async Task SplatKeysAreVisibleOnlyForOneProvedImmediateConsumer(string key, bool secondConsumer)
    {
        var source = "$options = @{ " + key + " = 8 }\nSend-Relay @options" +
            (secondConsumer ? "\nSend-Relay @options" : "");
        var result = await FindUseAsync(source, source.IndexOf(key, StringComparison.Ordinal) + 2);
        if (secondConsumer) Assert.Null(result);
        else Assert.Equal(new SourceParameterUse(key.Trim('\''), source.IndexOf("Send-Relay", StringComparison.Ordinal)), result);
    }

    [Fact]
    public async Task DoesNotGuessAnAliasCollisionOrRuntimeDynamicParameter()
    {
        var use = new SourceParameterUse("Delay", 0);
        const string duplicate = "function Send-Relay { param([Alias('Delay')]$Timeout, $Delay) }";
        const string dynamic = "function Send-Relay { param($Delay) dynamicparam { } end { } }";
        Assert.Null(await FindDeclarationAsync(duplicate, use, duplicate.IndexOf("Send-Relay", StringComparison.Ordinal)));
        Assert.Null(await FindDeclarationAsync(dynamic, use, dynamic.IndexOf("Send-Relay", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ScriptParameterAnchorCannotDriftIntoANestedFunction()
    {
        const string script = "param([Alias('Delay')]$Timeout)\nfunction Send-Relay { param($Delay, $Extra) }";
        var target = await FindDeclarationAsync(script, new("Delay", 0), 0, scriptEntry: true);
        Assert.Equal(new SourceParameterDeclaration("-Timeout", script.IndexOf("$Timeout", StringComparison.Ordinal)), target);
        Assert.Null(await FindDeclarationAsync(script, new("Extra", 0), 0, scriptEntry: true));
    }

    private static Task<SourceParameterUse?> FindUseAsync(string source, int offset) =>
        PowerShellScriptParseService.GetSourceParameterUseAsync(source, offset, TestContext.Current.CancellationToken);

    private static Task<SourceParameterDeclaration?> FindDeclarationAsync(string source, SourceParameterUse use,
        int offset, bool scriptEntry = false) =>
        PowerShellScriptParseService.GetSourceParameterDeclarationAsync(source, use, offset, scriptEntry, TestContext.Current.CancellationToken);
}
