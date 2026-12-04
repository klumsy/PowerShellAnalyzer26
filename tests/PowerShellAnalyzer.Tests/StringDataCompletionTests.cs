using System.Management.Automation.Language;
using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class StringDataCompletionTests
{
    internal const string Data = "# Fleet labels\nRelayName = Alder\nHarbor's relay = North pier\nStatusText = Ready\\nNow";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("(ConvertFrom-StringData 'RelayName=Alder').Rel^Old", "RelOld", "RelayName", "Alder")]
    [InlineData("(ConvertFrom-StringData 'RelayName:Alder' ':').Rel^Old", "RelOld", "RelayName", "Alder")]
    [InlineData("(Microsoft.PowerShell.Utility\\ConvertFrom-StringData -StringData DATA)['Har^Old']", "'HarOld'", "'Harbor''s relay'", "North pier")]
    [InlineData("(DATA | ConvertFrom-StringData).Sta^Old", "StaOld", "StatusText", "Ready\nNow")]
    [InlineData("$labels = ConvertFrom-StringData DATA\n$labels.'Har^Old'", "'HarOld'", "'Harbor''s relay'", "North pier")]
    [InlineData("$labels = ConvertFrom-StringData -Delimiter ':' @'\nRelayName : Alder\n'@\n$labels.Rel^Old", "RelOld", "RelayName", "Alder")]
    [InlineData("@(DATA | ConvertFrom-StringData)[0].Rel^Old", "RelOld", "RelayName", "Alder")]
    [InlineData("(DATA | ConvertFrom-StringData | Where-Object { $_.RelayName -eq 'Alder' }).Rel^Old", "RelOld", "RelayName", "Alder")]
    public async Task LiteralCompletionMatchesPowerShellOnBothSurfaces(string marked, string replaced, string inserted, string result)
    {
        var (text, caret) = Parse(marked);
        await using var session = new PowerShellSession("string-data");
        var completed = text;
        foreach (var items in new[] { await session.CompleteEditorAsync(text, caret, Token), await session.CompleteAsync(text, caret, Token) })
        {
            var choice = Assert.Single(items, item => IsStringData(item) && item.CompletionText == inserted);
            Assert.Equal(replaced, text.Substring(choice.ReplacementIndex, choice.ReplacementLength));
            Assert.True(await choice.SourceDiskWitness!.IsCurrentAsync(Token));
            completed = text.Remove(choice.ReplacementIndex, choice.ReplacementLength).Insert(choice.ReplacementIndex, choice.CompletionText);
        }
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("labels"));
        Assert.Equal(result, Assert.Single(await ExecuteAsync(session, completed)));
    }

    [Theory]
    [InlineData("(Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'messages [north].txt') | ConvertFrom-StringData)['Har^Old']")]
    [InlineData("(ConvertFrom-StringData -StringData (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'messages [north].txt'))).Har^Old")]
    public async Task ResourceFileCompletionUsesLiteralPathsAndExpiresOnFileChange(string marked)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var path = Path.Combine(files.Root, "messages [north].txt");
        await File.WriteAllTextAsync(path, Data, Encoding.Unicode, Token);
        await using var session = new PowerShellSession("string-data-file", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        var request = files.Request(marked + " # keep");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsStringData);
        Assert.Equal("'Harbor''s relay'", row.CompletionText);
        Assert.Contains("messages [north].txt", row.ToolTip);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Equal("# On disk", await File.ReadAllTextAsync(files.CallerPath, Token));

        await File.WriteAllTextAsync(files.CallerPath, request.Caller.Text.Remove(row.ReplacementIndex, row.ReplacementLength)
            .Insert(row.ReplacementIndex, row.CompletionText), Token);
        Assert.Equal("North pier", Assert.Single(await ExecuteAsync(session, $"& '{CodeGeneration.EscapeSingleQuotedStringContent(files.CallerPath)}'")));
        await File.WriteAllTextAsync(path, Data.Replace("Harbor's relay", "Harbor's spare", StringComparison.Ordinal), Token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.Equal("'Harbor''s spare'", Assert.Single(await session.CompleteEditorAsync(request, Token), IsStringData).CompletionText);
    }

    [Theory]
    [InlineData("(Get-Content './messages.txt' | ConvertFrom-StringData).Rel^Old")]
    [InlineData("(Get-Content -Raw './*.txt' | ConvertFrom-StringData).Rel^Old")]
    [InlineData("(Get-Content -Raw -Path (Join-Path $PSScriptRoot 'messages [north].txt') | ConvertFrom-StringData).Rel^Old")]
    [InlineData("(Get-Content -Raw './messages.txt' 2>$null | ConvertFrom-StringData).Rel^Old")]
    [InlineData("(ConvertFrom-StringData (Get-Content -Raw './messages.txt' | Select-Object -First 1)).Rel^Old")]
    public async Task WorkspaceCompletionRequiresASingleProvenRawRead(string marked)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(Path.Combine(files.Root, "messages.txt"), Data, Token);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "messages [north].txt"), Data, Token);
        await using var session = new PowerShellSession("unproven-string-data-file", objectInspection: null, preloadBundledManagement: true);
        session.NativeRunspace.SessionStateProxy.Path.SetLocation(files.Root);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(marked), Token), IsStringData);
    }

    [Theory]
    [InlineData("(ConvertFrom-StringData @\"\nRelayName=$env:USER\n\"@\n).Rel^Old")]
    [InlineData("(ConvertFrom-StringData @'\nRelayName=Alder\nrelayname=Harbor\n'@\n).Rel^Old")]
    [InlineData("(ConvertFrom-StringData @'\nRelayName=Alder\nInvalid line\n'@\n).Rel^Old")]
    [InlineData("(ConvertFrom-StringData @'\nRelayName=Alder\nInvalid=\\q\n'@\n).Rel^Old")]
    [InlineData("(ConvertFrom-StringData DATA)[0].Rel^Old")]
    [InlineData("(DATA | ConvertFrom-StringData -StringData 'RelayName=Other').Rel^Old")]
    [InlineData("(ConvertFrom-StringData DATA -Delimiter $separator).Rel^Old")]
    [InlineData("function ConvertFrom-StringData { throw 'never run' }; (ConvertFrom-StringData DATA).Rel^Old")]
    [InlineData("Set-Alias ConvertFrom-StringData Write-Output; (ConvertFrom-StringData DATA).Rel^Old")]
    public async Task AmbiguousInputsDoNotProduceSpeculativeKeys(string marked)
    {
        var (text, caret) = Parse(marked);
        await using var session = new PowerShellSession("unproven-string-data");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsStringData);
        Assert.DoesNotContain(await session.CompleteAsync(text, caret, Token), IsStringData);
    }

    [Theory]
    [InlineData("function ConvertFrom-StringData { throw 'completion must not call this' }")]
    [InlineData("$PSDefaultParameterValues['ConvertFrom-StringData:Delimiter'] = ':'")]
    [InlineData("$labels = @{ RelayName = 'already bound' }")]
    public async Task DelayedCompletionRechecksItsBinding(string change)
    {
        var (text, caret) = Parse("$labels = ConvertFrom-StringData DATA\n$labels.Rel^Old");
        await using var session = new PowerShellSession("string-data-witness");
        var row = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsStringData);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsStringData);
    }

    internal static bool IsStringData(CompletionItem row) =>
        row.SourceDiskWitness is not null && row.ToolTip.Contains("output: StringData ", StringComparison.Ordinal);

    private static (string Text, int Caret) Parse(string marked)
    {
        var script = marked.Replace("DATA", "@'\n" + Data + "\n'@\n", StringComparison.Ordinal);
        var caret = script.IndexOf('^');
        return (script.Remove(caret, 1), caret);
    }

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string text)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(text), Token);
        await foreach (var entry in events.ReadAllAsync(Token))
        {
            Assert.False(entry is ErrorReceivedEvent, (entry as ErrorReceivedEvent)?.Text);
            if (entry is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not report completion.");
    }
}
