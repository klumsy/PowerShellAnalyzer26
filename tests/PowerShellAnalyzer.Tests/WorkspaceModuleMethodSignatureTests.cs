using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleMethodSignatureTests
{
    internal const string Preamble = "using module './Route.psm1'\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("[PsaHarborGauge]::new('Pier'^)", "new", "site", 2)]
    [InlineData("[PsaHarborGauge]::new(4, ^)", "new", "level", 2)]
    [InlineData("[PsaHarborGauge]::Category(^)", "Category", "code", 1)]
    [InlineData("\"Zone: $([PsaHarborGauge]::Category(^))\"", "Category", "code", 1)]
    [InlineData("([PsaHarborGauge]::new('Pier')).Describe('Pier', ^)", "Describe", "limit", 3)]
    [InlineData("$gauge = [PsaHarborGauge]::new('Pier')\n$gauge.Describe(4, ^)", "Describe", "format", 3)]
    [InlineData("$gauge = [PsaHarborGauge]::new('Pier')\n\"Station: $($gauge.Describe('Pier', ^))\"", "Describe", "limit", 3)]
    [InlineData("param([PsaHarborGauge]$gauge)\n$gauge.Describe(4, ^)", "Describe", "format", 3)]
    [InlineData("function Read-Station([PsaHarborGauge]$gauge) { $gauge.Describe('Pier', ^) }", "Describe", "limit", 3)]
    [InlineData("[PsaHarborGauge]$gauge = $(throw 'never evaluate'); $gauge.Describe(^)", "Describe", "count", 3)]
    [InlineData("[PsaHarborGauge]::new('Pier').ExplicitOnly(^)", "ExplicitOnly", "flag", 1)]
    [InlineData("[PsaHarborBase]::new(^)", "new", null, 1)]
    public async Task ReadsOverloadsAndArgumentSlotsWithoutImportingOrConstructing(
        string input, string method, string? parameter, int overloads)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var marker = WriteClass(files);
        await using var session = new PowerShellSession("workspace-method-signature");
        var request = Request(files, input);
        var result = input.Contains("(^)", StringComparison.Ordinal)
            ? await session.GetEditorMethodOpeningSignatureHelpAsync(request, Token)
            : await session.GetEditorCommandSignatureHelpAsync(request, Token);
        var help = Assert.IsType<CommandSignatureHelp>(result);
        Assert.True(help.IsPowerShellMethod);
        Assert.False(help.IsDotNetMethod);
        Assert.Equal(CommandSignatureSource.LocalModuleDisk, help.Source);
        Assert.Equal((method, "Route.psm1"), (help.CommandName, help.SourceFileName));
        Assert.Equal(overloads, help.Signatures.Count);
        Assert.Equal(parameter, help.Signatures[help.SelectedIndex].ActiveParameter);
        Assert.Equal('(', request.Caller.Text[help.InvocationNameEndOffset!.Value - 1]);
        Assert.True(await help.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(File.Exists(marker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaHarborGaugeMarker",
            CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("$gauge = [PsaHarborGauge]::new('Pier'); Set-Variable gauge 'other'; $gauge.Describe(^)")]
    [InlineData("if ($true) { $gauge = [PsaHarborGauge]::new('Pier') }; $gauge.Describe(^)")]
    [InlineData("[PsaHarborGauge]::Create().Describe(^)")]
    [InlineData("[PsaHarborGauge]::new('Pier').$dynamic(^)")]
    [InlineData("[PsaHarborGauge]::Category[int](^)")]
    [InlineData("class PsaHarborGauge { [string] $Local }\n[PsaHarborGauge]::Category(^)")]
    [InlineData("$gauge = [PsaHarborGauge]::new('Pier')\n\"$($gauge = 'elsewhere') $($gauge.Describe(^))\"")]
    [InlineData("$gauge = [PsaHarborGauge]::new('Pier')\n\"$($gauge = 'elsewhere'; $gauge.Describe(^))\"")]
    public async Task DoesNotGuessAnUnprovedReceiverOrCall(string input)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var marker = WriteClass(files);
        await using var session = new PowerShellSession("workspace-method-unproved");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(Request(files, input), Token));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task RechecksChangedDeclarationsAndAcceptsAnExactOpenDraft()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var marker = WriteClass(files);
        await using var session = new PowerShellSession("workspace-method-witness");
        const string call = "[PsaHarborGauge]::new('Pier').Describe('Pier', ^)";
        var first = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(Request(files, call), Token));
        var saved = await File.ReadAllTextAsync(files.ModulePath, Token);
        var changed = saved.Replace("$limit", "$ceiling", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.ModulePath, changed, Token);
        Assert.False(await first.SourceDiskWitness!.IsCurrentAsync(Token));
        var next = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(Request(files, call), Token));
        Assert.Equal("ceiling", next.Signatures[next.SelectedIndex].ActiveParameter);

        var draft = new WorkspaceScriptSnapshot(files.ModulePath, changed.Replace("$ceiling", "$threshold", StringComparison.Ordinal), 4);
        var open = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(Request(files, call, draft), Token));
        Assert.Equal(CommandSignatureSource.LocalModuleDraft, open.Source);
        Assert.Equal("threshold", open.Signatures[open.SelectedIndex].ActiveParameter);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task EarlierSignatureMatchesTheOverloadsThatPowerShellActuallyBinds()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var marker = WriteClass(files);
        await using var session = new PowerShellSession("workspace-method-compare");
        const string call = "[PsaHarborGauge]::new('Pier').Describe('Pier', ^3)";
        var draft = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(Request(files, call), Token));
        Assert.False(File.Exists(marker));
        await File.WriteAllTextAsync(files.CallerPath, Preamble + """
            $global:psaHarborGaugeInstance = [PsaHarborGauge]::new('Pier')
            $psaHarborGaugeInstance.Describe('Pier', 3)
            """, Token);
        var events = await session.ExecuteAsync(new("& '" + files.CallerPath.Replace("'", "''", StringComparison.Ordinal) + "'"), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent complete) summary = complete.Summary;
        }
        Assert.Equal("Pier", await File.ReadAllTextAsync(marker, Token));
        Assert.Equal(["Pier:3"], Assert.IsType<ExecutionSummary>(summary).OutputObjects);
        const string liveText = "$psaHarborGaugeInstance.Describe('Pier', ";
        var live = Assert.IsType<CommandSignatureHelp>(await session.GetCommandSignatureHelpAsync(liveText, liveText.Length, Token));
        Assert.True(live.IsDotNetMethod);
        Assert.Equal(Fingerprints(live), Fingerprints(draft));

        static string[] Fingerprints(CommandSignatureHelp help) => help.Signatures
            .Select(set => string.Join(",", set.Parameters.Select(parameter => parameter.TypeName + " " + parameter.Name)))
            .Order(StringComparer.Ordinal).ToArray();
    }

    internal static WorkspaceSignatureHelpRequest Request(WorkspaceModuleCompletionTests.Files files, string input,
        params WorkspaceScriptSnapshot[] drafts)
    {
        var request = files.Request(Preamble + input, drafts);
        return new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts);
    }

    internal static string WriteClass(WorkspaceModuleCompletionTests.Files files)
    {
        var marker = Path.Combine(files.Root, "constructed.txt");
        File.WriteAllText(files.ModulePath, $$"""
            class PsaHarborBase {
                [string] Describe([int] $count) { return [string]$count }
            }

            class PsaHarborGauge : PsaHarborBase {
                PsaHarborGauge([string] $site) {
                    [System.IO.File]::WriteAllText('{{marker.Replace("'", "''", StringComparison.Ordinal)}}', $site)
                }
                PsaHarborGauge([int] $code, [int] $level) {}
                [string] Describe([string] $station, [int] $limit) { return "${station}:$limit" }
                [string] Describe([int] $code, [string] $format) { return "$code $format" }
                hidden [bool] ExplicitOnly([bool] $flag) { return $flag }
                static [string] Category([int] $code) { return [string]$code }
            }

            function Get-PsaHarborGaugeMarker { 'Loaded' }
            """);
        return marker;
    }
}
