using System.Management.Automation.Language;
using System.Reflection;
using System.Runtime.Loader;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class MethodSignatureHelpIntegrationTests
{
    [Theory]
    [InlineData("[string]::Join(<caret>)", "Join")]
    [InlineData("[Array]::IndexOf[int](<caret>)", "IndexOf")]
    [InlineData("Write-Output ( <caret>", null)]
    [InlineData("[string]::Join('x', (<caret>", null)]
    [InlineData("[string]::Join('x', <caret>)", null)]
    [InlineData("'[string]::Join(<caret>'", null)]
    [InlineData("\"Status: $([Math]::Max(<caret>))\"", "Max")]
    [InlineData("\"Status: $([Math]::Max(<caret>)\"", "Max")]
    [InlineData("\"Status: $([Math]::Max(<caret>", "Max")]
    [InlineData("@\"\r\nStatus: $([Array]::IndexOf[int](<caret>))\r\n\"@", "IndexOf")]
    [InlineData("\"Literal: [Math]::Max(<caret>\"", null)]
    [InlineData("\"Literal: `$([Math]::Max(<caret>))\"", null)]
    [InlineData("@'\nStatus: $([Array]::IndexOf[int](<caret>))\n'@", null)]
    [InlineData("\"Literal: $(# [Math]::Max(<caret>\n)\"", null)]
    [InlineData("[string]::Join(# [Math]::Max(<caret>", null)]
    [InlineData("#requires -Modules PsaMethodAutoFixture\n[string]::Join(<caret>", null)]
    [InlineData("$computed.Value.Substring(<caret>", null)]
    public async Task AutomaticQueryOnlyDescribesTheExactVerifiedOpener(string marked, string? name)
    {
        await using var session = new PowerShellSession("method-opener");
        var caret = marked.IndexOf("<caret>", StringComparison.Ordinal);
        var text = marked.Replace("<caret>", string.Empty, StringComparison.Ordinal);
        var help = await session.GetMethodOpeningSignatureHelpAsync(text, caret, stop: null, Token);
        Assert.Equal(name, help?.CommandName);
        if (name is not null)
        {
            Assert.True(help!.IsDotNetMethod);
            Assert.Equal(caret, help.InvocationNameEndOffset);
        }
    }

    [Theory]
    [InlineData("('abc').Substring(1, <caret>)", "Substring", "length", 1)]
    [InlineData("Write-Output ([string]::Join('a,b', <caret>))", "Join", "value", 1)]
    [InlineData("[Math]::Max([Math]::Min(1, 2), <caret>)", "Max", "val2", 1)]
    [InlineData("[System.Collections.Generic.KeyValuePair[string,int]]::new('a', <caret>)", "new", "value", 1)]
    [InlineData("[Array]::IndexOf[int](@(1, 2), <caret>)", "IndexOf", "value", 1)]
    [InlineData("([string]$undefined)?.PadLeft(10, <caret>)", "PadLeft", "paddingChar", 1)]
    [InlineData("[string]::Join('a,b', <caret>", "Join", "value", 1)]
    [InlineData("\"Status: $([Math]::Max([Math]::Min(1, 2), <caret>3))\"", "Max", "val2", 1)]
    [InlineData("\"Outer: $([string]::Concat(\"Inner: $([Math]::Max(1, <caret>2))\", 'after'))\"", "Max", "val2", 1)]
    [InlineData("\"Outer: $([Math]::Max(\"Inner: $([Math]::Min(1, 2)), literal\", <caret>3))\"", "Max", "val2", 1)]
    [InlineData("\"First: $([Math]::Min(1, 2)); second: $([Math]::Max(1, <caret>3))\"", "Max", "val2", 1)]
    [InlineData("\"Status: $([Math]::Max(1, <caret>", "Max", "val2", 1)]
    [InlineData("@\"\r\nRelay: $(('abc').Substring(1, <caret>2))\r\n\"@", "Substring", "length", 1)]
    public async Task FindsOverloadsAndCountsOnlySeparatorsBelongingToTheInvocation(string marked, string member,
        string parameter, int position)
    {
        await using var session = new PowerShellSession("method-signature");
        var caret = marked.IndexOf("<caret>", StringComparison.Ordinal);
        var text = marked.Replace("<caret>", string.Empty, StringComparison.Ordinal);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(text, caret, Token));
        Assert.True(help.IsDotNetMethod);
        Assert.Equal(member, help.CommandName);
        var selected = help.Signatures[help.SelectedIndex];
        Assert.Equal(parameter, selected.ActiveParameter);
        Assert.Equal(position, Assert.Single(selected.Parameters, item => item.Name == parameter).Position);
        Assert.Contains(parameter, selected.Syntax);
        Assert.True(help.InvocationStartOffset < help.InvocationNameEndOffset && help.InvocationNameEndOffset <= caret);
        Assert.Equal('(', text[help.InvocationNameEndOffset!.Value - 1]);
        if (member == "IndexOf")
        {
            Assert.Equal("int", selected.Parameters[position].TypeName);
        }
    }

    [Theory]
    [InlineData("[Math]::Max(17, <caret>)", "int")]
    [InlineData("[Math]::Max(-17.5, <caret>)", "double")]
    [InlineData("[Math]::Max((17), <caret>", "int")]
    [InlineData("[Math]::Max($unknown, 17.5<caret>)", "double")]
    [InlineData("\"Status: $([Math]::Max(17.5, <caret>", "double")]
    [InlineData("\"Status: $([Math]::Max(17, <caret>", "int")]
    [InlineData("[System.Text.StringBuilder]::new('North Quay'<caret>)", "string")]
    [InlineData("([System.Text.StringBuilder]::new()).Append($false<caret>)", "bool")]
    public async Task PrefersTypedLiteralMatchesWithoutRemovingOverloads(string marked, string type)
    {
        await using var session = new PowerShellSession("method-signature-literals");
        var caret = marked.IndexOf("<caret>", StringComparison.Ordinal);
        var text = marked.Replace("<caret>", string.Empty, StringComparison.Ordinal);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(text, caret, Token));
        var selected = help.Signatures[help.SelectedIndex];
        Assert.Equal(type, selected.Parameters[0].TypeName);
        Assert.Contains(help.Signatures, signature => signature.Parameters.Count != 0 &&
            signature.Parameters[0].TypeName != type);
    }

    [Fact]
    public async Task DoesNotUseLaterOrComputedArgumentsToPickAnOverload()
    {
        await using var session = new PowerShellSession("method-signature-literal-boundary");
        await RunAsync(session, "$global:signatureHits = 0; $global:argument = [double]17");
        const string prefix = "[Math]::Max(";
        var baseline = Assert.IsType<CommandSignatureHelp>(await session.GetCommandSignatureHelpAsync(
            prefix + "$unknown, $unknown)", prefix.Length, Token));

        foreach (var marked in new[] { "<caret>17.5, 23.5)", "17.<caret>5, 23.5)", "$argument, <caret>23.5)",
            "$($global:signatureHits++; 17.5), <caret>$unknown)" })
        {
            var caret = prefix.Length + marked.IndexOf("<caret>", StringComparison.Ordinal);
            var text = prefix + marked.Replace("<caret>", string.Empty, StringComparison.Ordinal);
            var help = Assert.IsType<CommandSignatureHelp>(await session.GetCommandSignatureHelpAsync(text, caret, Token));
            Assert.Equal(baseline.SelectedIndex, help.SelectedIndex);
            Assert.Equal(baseline.Signatures.Select(signature => signature.Syntax), help.Signatures.Select(signature => signature.Syntax));
        }
        const string interpolation = "\"Rate: $([Math]::Max($($global:signatureHits++; 17.5), <caret>$unknown))\"";
        var nested = Assert.IsType<CommandSignatureHelp>(await session.GetCommandSignatureHelpAsync(
            interpolation.Replace("<caret>", string.Empty, StringComparison.Ordinal),
            interpolation.IndexOf("<caret>", StringComparison.Ordinal), Token));
        Assert.Equal("Max", nested.CommandName);
        Assert.Equal("val2", nested.Signatures[nested.SelectedIndex].ActiveParameter);
        await RunAsync(session, "if ($global:signatureHits -ne 0) { throw 'Signature evaluated a computed argument' }");
    }

    [Theory]
    [InlineData("\"Report: $([string]::Join(',', $(Get-Process -Id <caret>)))\"", "Get-Process")]
    [InlineData("\"Report: $([Math]::Max(1, # not an argument <caret>\n2))\"", null)]
    [InlineData("\"Report: $([Math]::Max(1, 2)) then [Math]::Min(<caret>\"", null)]
    public async Task InterpolationKeepsCommandContextsAndStopsAtLiteralTextOrComments(string marked, string? name)
    {
        await using var session = new PowerShellSession("interpolation-boundaries");
        if (name is not null) await RunAsync(session, "Import-Module Microsoft.PowerShell.Management");
        var caret = marked.IndexOf("<caret>", StringComparison.Ordinal);
        var text = marked.Replace("<caret>", string.Empty, StringComparison.Ordinal);
        var help = await session.GetEditorCommandSignatureHelpAsync(text, caret, Token);
        Assert.Equal(name, help?.CommandName);
        if (help is not null) Assert.False(help.IsDotNetMethod);
    }

    [Fact]
    public async Task ResolvesConstructorAndNestedStoredReceiversWithoutExecutingAnything()
    {
        await using var session = new PowerShellSession("method-signature-stored-path");
        await RunAsync(session, """
            $global:signatureHits = 0
            $global:station = [pscustomobject]@{ Metadata = @{ Names = @('North relay', 'Harbor relay'); Empty = $null } }
            Add-Member -InputObject $station -MemberType ScriptProperty -Name Computed -Value { $global:signatureHits++; 'unavailable' }
            """);
        const string created = "([System.Text.StringBuilder]::new($($global:signatureHits++; 'draft'))).Append(";
        var constructor = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(created, created.Length, Token));
        Assert.Equal("Append", constructor.CommandName);
        Assert.Equal("System.Text.StringBuilder", constructor.ModuleName);
        Assert.Contains(constructor.Signatures, set => set.Syntax.Contains("char", StringComparison.Ordinal));

        const string stored = "$station.Metadata['Names'][0].Substring(1, ";
        var path = Assert.IsType<CommandSignatureHelp>(await session.GetCommandSignatureHelpAsync(stored, stored.Length, Token));
        Assert.Equal("Substring", path.CommandName);
        Assert.Equal("string", path.ModuleName);
        Assert.Equal("length", path.Signatures[path.SelectedIndex].ActiveParameter);
        Assert.Equal(0, path.InvocationStartOffset);
        Assert.Equal(stored.IndexOf('(') + 1, path.InvocationNameEndOffset);

        foreach (var unsupported in new[]
        {
            "$station.Computed.Substring(", "$station.Metadata['Empty'].Substring(", "$station.Metadata['Names'][9].Substring(",
            "$station.Metadata[$($global:signatureHits++; 'Names')][0].Substring(", "$station.Metadata['Names'][0].Length.ToString(",
            "[string]::Copy('a').Substring(", "[System.IO.Stream]::new().Read(", "[Nullable[int]]::new(2).GetValueOrDefault("
        })
        {
            Assert.Null(await session.GetCommandSignatureHelpAsync(unsupported, unsupported.Length, Token));
        }
        await RunAsync(session, "if ($global:signatureHits -ne 0) { throw 'Signature evaluated a receiver or argument' }");
    }

    [Theory]
    [InlineData("$builder = [System.Text.StringBuilder]::new($($global:signatureHits++; 'demo'))\n$builder.Append(<caret>", "Append", "System.Text.StringBuilder")]
    [InlineData("$text = 'North Quay'; $text.Substring(<caret>1)", "Substring", "string")]
    [InlineData("[string]$text = $(throw 'must not evaluate')\n($text).Substring(1, <caret>)", "Substring", "string")]
    [InlineData("param([string]$text)\n$text.Substring(<caret>)", "Substring", "string")]
    [InlineData("function Read-Relay([string]$text) { $result = $text.Substring(<caret>) }", "Substring", "string")]
    [InlineData("function Read-Relay { param([Parameter(Mandatory)][string]$text) $text.Substring(<caret>) }", "Substring", "string")]
    public async Task EditorDescribesDirectDraftReceiversWithoutEvaluatingTheirDefinitions(string marked, string member, string type)
    {
        await using var session = new PowerShellSession("method-signature-draft-receiver");
        await RunAsync(session, "$global:signatureHits = 0");
        var caret = marked.IndexOf("<caret>", StringComparison.Ordinal);
        var draft = marked.Replace("<caret>", string.Empty, StringComparison.Ordinal);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(draft, caret, Token));
        Assert.Equal((member, type, CommandSignatureSource.EditorDraft), (help.CommandName, help.ModuleName, help.Source));
        Assert.True(help.IsDotNetMethod);
        Assert.Null(await session.GetCommandSignatureHelpAsync(draft, caret, Token));
        await RunAsync(session, "if ($global:signatureHits -ne 0) { throw 'Draft initializer was evaluated' }");
    }

    [Fact]
    public async Task DraftReceiversDoNotBorrowFromAnotherScopeBranchOrAnInterveningCommand()
    {
        await using var session = new PowerShellSession("method-signature-draft-scope");
        await RunAsync(session, "$global:liveReceiver = 'stored'; $global:probe = 0");
        const string explicitType = "[System.Text.StringBuilder]$liveReceiver = $null; $liveReceiver.Append(";
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(explicitType, explicitType.Length, Token));
        Assert.Equal(CommandSignatureSource.EditorDraft, help.Source);
        const string literalWithoutConstraint = "$liveReceiver = [System.Text.StringBuilder]::new(); $liveReceiver.Substring(";
        var live = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            literalWithoutConstraint, literalWithoutConstraint.Length, Token));
        Assert.Equal(CommandSignatureSource.Runspace, live.Source);
        foreach (var draft in new[]
        {
            "$target.Substring(<caret>); $target = 'later'",
            "if ($true) { $target = 'conditional' }; $target.Substring(<caret>)",
            "$target = 'outer'; function Invoke-Scope { $target.Substring(<caret>) }",
            "$target = 'prior'; Set-Variable target 18; $target.Substring(<caret>)",
            "$target = 'prior'; & { $target.Substring(<caret>) }",
            "$target = $( $global:probe++; 'computed' ); $target.Substring(<caret>)",
            "function Invoke-Scope { process { $target = 'text'; $target.Substring(<caret>) } }",
        })
        {
            var caret = draft.IndexOf("<caret>", StringComparison.Ordinal);
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(
                draft.Replace("<caret>", string.Empty, StringComparison.Ordinal), caret, Token));
        }
        await RunAsync(session, "if ($global:probe -ne 0) { throw 'A draft expression was evaluated' }");
    }

    [Fact]
    public async Task ACommandInsideAnArgumentKeepsItsOwnSignature()
    {
        await using var session = new PowerShellSession("method-signature-nesting");
        await RunAsync(session, "Import-Module Microsoft.PowerShell.Utility");
        const string head = "[Math]::Max($(Get-Random -Maximum 4";
        const string tail = "), 2)";
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(head + tail, head.Length, Token));
        Assert.False(help.IsDotNetMethod);
        Assert.Equal("Get-Random", help.CommandName);
        Assert.Equal("Maximum", help.Signatures[help.SelectedIndex].ActiveParameter);
    }

    [Fact]
    public async Task LiveVariableOverloadsAgreeWithSdkCompletionWithoutExecutingTheDraft()
    {
        await using var session = new PowerShellSession("method-signature-live");
        await RunAsync(session, "$global:message = 'hello'; $global:signatureHits = 0");
        const string completionText = "$message.Substring";
        var completion = await session.CompleteAsync(completionText, completionText.Length, Token);
        var candidate = Assert.Single(completion, item => item.Kind == CompletionKind.Method && item.ListItemText == "Substring");
        await RunAsync(session, """
            function TabExpansion2 { $global:signatureHits++; throw 'must not invoke completion' }
            function Get-Receiver { $global:signatureHits++; 'secret' }
            $global:holder = [pscustomobject]@{ Id = 1 }
            Add-Member -InputObject $holder -MemberType ScriptProperty -Name Message -Value { $global:signatureHits++; 'secret' }
            """);
        const string draft = "$message.Substring($($global:signatureHits++; 1), ";
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetCommandSignatureHelpAsync(draft, draft.Length, Token));
        Assert.Equal("string", help.ModuleName);
        Assert.Equal(candidate.ToolTip.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            help.Signatures.Select(signature => signature.Syntax));
        Assert.Equal("length", help.Signatures[help.SelectedIndex].ActiveParameter);
        foreach (var unsupported in new[] { "(Get-Receiver).Substring(", "$holder.Message.Substring(",
            "$message.$dynamic(", "([string]::Empty).Substring(", "$message.Substring(1)", "$message.Substring(1 # comment" })
        {
            Assert.Null(await session.GetCommandSignatureHelpAsync(unsupported, unsupported.Length, Token));
        }
        await RunAsync(session, "if ($global:signatureHits -ne 0) { throw 'Signature evaluated draft code' }");
    }

    [Fact]
    public async Task DeclinesAssemblyQualifiedDraftsBeforeEitherSignatureParserAttemptsDiscovery()
    {
        await using var session = new PowerShellSession("method-signature-no-discovery");
        var assembly = "PsaMethodSignatureAbsent" + Guid.NewGuid().ToString("N");
        var loadContext = AssemblyLoadContext.GetLoadContext(typeof(Parser).Assembly)!;
        var attempts = 0;
        Assembly? OnResolve(AssemblyLoadContext _, AssemblyName request)
        {
            if (request.Name == assembly)
            {
                Interlocked.Increment(ref attempts);
            }
            return null;
        }

        loadContext.Resolving += OnResolve;
        try
        {
            var draft = $"[PsaTest.MissingType, {assembly}]::Something(";
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(draft, draft.Length, Token));
            Assert.Equal(0, Volatile.Read(ref attempts));
        }
        finally
        {
            loadContext.Resolving -= OnResolve;
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task RunAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
    }
}
