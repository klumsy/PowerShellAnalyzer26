using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceRecordOutputCompletionTests
{
    internal const string ModuleProducer = """
        function Get-PsaTowerReading {
            [CmdletBinding()]
            param([int]$Noise = 3)
            process {
                $observed = $Noise + 7
                [pscustomobject]@{ SignalDb = $observed; 'Relay''s Station' = 'Alder Bay'; Zone = 'Coastal' }
                [pscustomobject]@{ Zone = 'Harbor'; 'Relay''s Station' = 'North Pier'; SignalDb = $Noise }
            }
        }
        """;
    private const string CallerFunction = ModuleProducer + "\n\n";
    internal const string NestedProducer = """
        function Get-PsaRelaySurvey {
            [pscustomobject]@{
                Zone = 'Coastal'
                Survey = [ordered]@{
                    'Relay''s status' = [pscustomobject]@{ FirmwareVersion = '2.8'; Ready = $true }
                    Readings = @(
                        [pscustomobject]@{ SignalDb = 42; 'Noise floor' = 10 }
                        [pscustomobject]@{ SignalDb = 39; 'Noise floor' = 11 }
                    )
                }
            }
            [pscustomobject]@{
                Survey = [ordered]@{
                    Readings = @(
                        [pscustomobject]@{ 'Noise floor' = 9; SignalDb = 43 },
                        [pscustomobject]@{ 'Noise floor' = 11; SignalDb = 41 }
                    )
                    'Relay''s status' = [pscustomobject]@{ Ready = $true; FirmwareVersion = '2.9' }
                }
                Zone = 'Harbor'
            }
        }
        """;
    internal const string ConditionalProducer = """
        function Get-PsaBranchReading {
            param([string]$Band)

            if ($Band -eq 'Ridge') {
                return [pscustomobject]@{
                    Band = 'Ridge'
                    Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 42; TemperatureC = 8 }) }
                    RidgeOnly = $true
                }
            } elseif (-not $Band) {
                return
            }

            [pscustomobject]@{
                Band = 'Harbor'
                Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 19; HumidityPercent = 72 }) }
                HarborOnly = $true
            }
        }
        """;
    internal const string SwitchProducer = """
        function Get-PsaSwitchReading {
            param([string[]]$Band)
            switch -Wildcard ($Band) {
                'Ignore*' { continue }
                'Ridge*' {
                    [pscustomobject]@{
                        Band = 'Ridge'
                        Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 42; TemperatureC = 8 }) }
                    }
                    break
                }
                default {
                    [pscustomobject]@{
                        Band = 'Harbor'
                        Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 19; HumidityPercent = 72 }) }
                    }
                }
            }
        }
        """;
    private const string Import = "Import-Module -Name \"$PSScriptRoot/Route.psm1\"\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("(Get-PsaTowerReading).Sig^Old", "SigOld", "SignalDb")]
    [InlineData("(Get-PsaTowerReading).'^relay typo'", "'relay typo'", "'Relay''s Station'")]
    [InlineData("$tower = Get-PsaTowerReading\n$tower.^", "", "'Relay''s Station'")]
    [InlineData("Get-PsaTowerReading | Select-Object -Property Zone,Sig^Old", "SigOld", "SignalDb")]
    [InlineData("Get-PsaTowerReading | Select-Object -First 1 -Property Zone,Sig^Old", "SigOld", "SignalDb")]
    [InlineData("Get-PsaTowerReading | Sort-Object -Property Zone | Where-Object { $_.Sig^Old -gt 5 }", "SigOld", "SignalDb")]
    [InlineData("Get-PsaTowerReading | Where-Object { $_.SignalDb -gt 5 } | Select-Object -First 1 | Group-Object -Property Rel^Old", "RelOld", "'Relay''s Station'")]
    [InlineData("$tower = Get-PsaTowerReading\n$tower | Measure-Object -Property Sig^Old", "SigOld", "SignalDb")]
    [InlineData("$tower = Get-PsaTowerReading | Sort-Object -Property Zone\n$tower[0].Rel^Old", "RelOld", "'Relay''s Station'")]
    public async Task DraftRecordsCompleteInMemberAndPropertySlotsWithoutCreatingLiveCommands(string query, string replaced, string expected)
    {
        var (text, caret) = RemoveMarker(CallerFunction + query);
        await using var session = new PowerShellSession("draft-record-output");
        foreach (var rows in new[] { await session.CompleteEditorAsync(text, caret, Token), await session.CompleteAsync(text, caret, Token) })
        {
            var row = Assert.Single(rows, row => row.CompletionText == expected);
            Assert.Equal(replaced, text.Substring(row.ReplacementIndex, row.ReplacementLength));
            if (row.SourceDiskWitness is { } witness)
                Assert.True(await witness.IsCurrentAsync(Token));
        }
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaTowerReading", CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { $item.Survey.Readings[0].Sig^Typo }", "SigTypo", "SignalDb")]
    [InlineData("foreach ($item in (Get-PsaRelaySurvey)) { $found = $item.Survey.'Relay''s status'.Firm^Typo }", "FirmTypo", "FirmwareVersion")]
    [InlineData("$surveys = @(Get-PsaRelaySurvey)\nforeach ($item in $surveys) { $metric = 2; $item.Survey.Readings[1].'No^Typo' }", "'NoTypo'", "'Noise floor'")]
    [InlineData("foreach ($item in @(Get-PsaRelaySurvey)) { if ($item.Survey.Readings[0].Sig^Typo -gt 30) { $true } }", "SigTypo", "SignalDb")]
    [InlineData("foreach ($item in @(Get-PsaRelaySurvey)) { $item.Survey.'Relay''s status'.^ }", "", "Ready")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey | Sort-Object -Property Zone) { Write-Output -InputObject:$item.Survey.Readings[0].Sig^Typo }", "SigTypo", "SignalDb")]
    public async Task ForEachLoopItemCompletesTheVerifiedSourceShapeWithoutRunningIt(string query, string replaced, string expected)
    {
        var (text, caret) = RemoveMarker(NestedProducer + "\n\n" + query);
        await using var session = new PowerShellSession("draft-foreach-record-output");
        foreach (var rows in new[] { await session.CompleteEditorAsync(text, caret, Token), await session.CompleteAsync(text, caret, Token) })
        {
            var row = Assert.Single(rows, candidate => IsRecord(candidate) && candidate.CompletionText == expected);
            Assert.Equal(replaced, text.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRelaySurvey", CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { $item = $null; $item.Survey.Readings[0].Sig^Typo }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { $script:item = 2; $item.Survey.Readings[0].Sig^Typo }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { Set-Variable item 2; $item.Survey.Readings[0].Sig^Typo }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { $item.Survey.Readings[0].Sig^Typo; [string]$item = 'changed' }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { & { $item.Survey.Readings[0].Sig^Typo } }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { Write-Output $(Set-Variable item 2) $item.Survey.Readings[0].Sig^Typo }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { foreach ($item in 1..3) { $item.Survey.Readings[0].Sig^Typo } }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey) { }\n$item.Survey.Readings[0].Sig^Typo")]
    [InlineData("$surveys = Get-PsaRelaySurvey\nSet-Variable surveys 2\nforeach ($item in $surveys) { $item.Survey.Readings[0].Sig^Typo }")]
    [InlineData("foreach ($item in Get-PsaRelaySurvey | Select-Object Zone) { $item.Survey.Readings[0].Sig^Typo }")]
    public async Task ForEachDoesNotUseTheOldShapeAfterWritesOrThroughUnverifiedScopes(string query)
    {
        var (text, caret) = RemoveMarker(NestedProducer + "\n\n" + query);
        await using var session = new PowerShellSession("unverified-foreach-record-output");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Theory]
    [InlineData("$surveys = @()")]
    [InlineData("[string]$item = ''")]
    public async Task ForEachWitnessRetiresWhenEitherDraftVariableGetsALiveBinding(string command)
    {
        const string query = "$surveys = @(Get-PsaRelaySurvey)\nforeach ($item in $surveys) { $item.Survey.Readings[0].Sig^Typo }";
        var (text, caret) = RemoveMarker(NestedProducer + "\n\n" + query);
        await using var session = new PowerShellSession("foreach-record-live-binding");
        var suggestion = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
        Assert.True(await suggestion.SourceDiskWitness!.IsCurrentAsync(Token));
        await ReadOutputAsync(session, command);
        Assert.False(await suggestion.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Theory]
    [InlineData("module")]
    [InlineData("dot-source")]
    [InlineData("script")]
    public async Task ForEachReadsEachWorkspaceProducerWithoutLoadingItAndMatchesNativeOutput(string origin)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var path = origin == "module" ? files.ModulePath : Path.Combine(files.Root, "Readings.ps1");
        var producer = origin == "script" ? """
            [pscustomobject]@{ Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 42 }) } }
            [pscustomobject]@{ Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 43 }) } }
            """ : NestedProducer;
        await File.WriteAllTextAsync(path, producer, Token);
        var use = origin switch
        {
            "module" => Import + "foreach ($item in Get-PsaRelaySurvey) { $item.Survey.Readings[0].Sig^Typo }",
            "dot-source" => ". \"$PSScriptRoot/Readings.ps1\"\nforeach ($item in (Get-PsaRelaySurvey)) { $item.Survey.Readings[0].Sig^Typo }",
            _ => "foreach ($item in @(& \"$PSScriptRoot/Readings.ps1\")) { $item.Survey.Readings[0].Sig^Typo }"
        };
        var request = files.Request(use);
        await using var editor = new PowerShellSession("passive-foreach-workspace-record");
        var candidate = Assert.Single(await editor.CompleteEditorAsync(request, Token), IsRecord);
        Assert.Equal("SignalDb", candidate.CompletionText);
        Assert.Equal("SigTypo", request.Caller.Text.Substring(candidate.ReplacementIndex, candidate.ReplacementLength));
        Assert.Empty(editor.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRelaySurvey", CommandTypes.Function, false));

        var nativePath = Path.Combine(files.Root, "RunVerified.ps1");
        await File.WriteAllTextAsync(nativePath, use.Replace("Sig^Typo", candidate.CompletionText, StringComparison.Ordinal), Token);
        await using var native = new PowerShellSession("native-foreach-workspace-record");
        var quotedPath = nativePath.Replace("'", "''", StringComparison.Ordinal);
        Assert.Equal(new object?[] { 42, 43 }, await ReadOutputAsync(native, $"& '{quotedPath}'"));
        Assert.True(await candidate.SourceDiskWitness!.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(path, "\n# producer changed", Token);
        Assert.False(await candidate.SourceDiskWitness!.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task ForEachUsesNonEnumerableDeclaredClrOutputWithoutRunningTheModule()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(files.ModulePath, """
            function Get-PsaLogFile {
                [OutputType([System.IO.FileInfo])]
                param()
                [System.IO.FileInfo]::new('fixture.log')
            }
            function Get-PsaLogBag {
                [OutputType([System.Collections.ArrayList])]
                param()
                Write-Output -NoEnumerate ([System.Collections.ArrayList]@(1, 2))
            }
            """, Token);
        await using var editor = new PowerShellSession("passive-foreach-clr-output");
        var request = files.Request(Import + "foreach ($file in Get-PsaLogFile) { $file.Ext^Typo }");
        var rows = await editor.CompleteEditorAsync(request, Token);
        var extension = Assert.Single(rows, row => row.CompletionText == "Extension");
        Assert.StartsWith("Declared output: Route.psm1", extension.ToolTip);
        Assert.Equal("ExtTypo", request.Caller.Text.Substring(extension.ReplacementIndex, extension.ReplacementLength));
        Assert.True(await extension.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Empty(editor.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaLogFile", CommandTypes.Function, false));

        var collection = files.Request(Import + "foreach ($item in Get-PsaLogBag) { $item.Cap^Typo }");
        Assert.DoesNotContain(await editor.CompleteEditorAsync(collection, Token),
            row => row.ToolTip.StartsWith("Declared output: Route.psm1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("(Get-PsaRelaySurvey)[0].Survey.Readings[0].Sig^Typo", "SigTypo", "SignalDb")]
    [InlineData("(Get-PsaRelaySurvey | Select-Object -First 1).Survey.Readings[0].Sig^Typo", "SigTypo", "SignalDb")]
    [InlineData("$report = Get-PsaRelaySurvey | Select-Object -First 1\n$report.Survey.Readings[1].'No^Typo'", "'NoTypo'", "'Noise floor'")]
    [InlineData("$report = Get-PsaRelaySurvey\n$report[0].Survey['Relay''s status'].Firm^Typo", "FirmTypo", "FirmwareVersion")]
    [InlineData("Get-PsaRelaySurvey | Sort-Object -Property Zone | Where-Object { $_.Survey.Readings[0].Sig^Typo -gt 40 }", "SigTypo", "SignalDb")]
    [InlineData("$report = Get-PsaRelaySurvey\n$report | ForEach-Object { $PSItem.Survey.'Relay''s status'.Re^Typo }", "ReTypo", "Ready")]
    [InlineData("@(Get-PsaRelaySurvey)[0].Survey.'Relay''s status'.^", "", "Ready")]
    [InlineData("$report = @(Get-PsaRelaySurvey)\n$report[0].Survey.Readings[1].Sig^Typo", "SigTypo", "SignalDb")]
    public async Task NestedDraftRecordsCompleteTheExactLeafWithoutRunningTheProducer(string query, string replaced, string expected)
    {
        var (text, caret) = RemoveMarker(NestedProducer + "\n\n" + query);
        await using var session = new PowerShellSession("nested-draft-record");
        foreach (var candidates in new[] { await session.CompleteEditorAsync(text, caret, Token), await session.CompleteAsync(text, caret, Token) })
        {
            var result = Assert.Single(candidates, item => item.CompletionText == expected);
            Assert.Equal(replaced, text.Substring(result.ReplacementIndex, result.ReplacementLength));
        }
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRelaySurvey", CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("(Get-PsaBranchReading -Band Ridge).Survey.Metrics[0].Sig^Typo", "SigTypo", "SignalDb")]
    [InlineData("$reading = Get-PsaBranchReading -Band Harbor\n$reading.Survey.Metrics[0].Sig^Typo", "SigTypo", "SignalDb")]
    [InlineData("Get-PsaBranchReading -Band Ridge | Select-Object -Property Su^Old", "SuOld", "Survey")]
    [InlineData("Get-PsaBranchReading -Band Harbor | Where-Object { $_.Survey.Metrics[0].Sig^Typo -gt 10 }", "SigTypo", "SignalDb")]
    public async Task OrdinaryConditionalProducerCompletesOnlyCommonFields(string query, string replaced, string field)
    {
        var (text, caret) = RemoveMarker(ConditionalProducer + "\n\n" + query);
        await using var session = new PowerShellSession("conditional-record-output");
        foreach (var rows in new[] { await session.CompleteEditorAsync(text, caret, Token), await session.CompleteAsync(text, caret, Token) })
        {
            var match = Assert.Single(rows, IsRecord);
            Assert.Equal(field, match.CompletionText);
            Assert.Equal(replaced, text.Substring(match.ReplacementIndex, match.ReplacementLength));
            Assert.True(await match.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaBranchReading", CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("if ($mode) { return [pscustomobject]@{ Reading = 1 } } else { [pscustomobject]@{ Reading = 2 } }", 1)]
    [InlineData("if ($mode) { [pscustomobject]@{ Reading = 1 }; return }; [pscustomobject]@{ Reading = 2 }", 1)]
    [InlineData("if (($mode -eq 1) -or $true) { [pscustomobject]@{ Reading = 1 } }; [pscustomobject]@{ Reading = 2 }", 2)]
    [InlineData("if ($mode) { return [pscustomobject]@{ Reading = 1 } }; [pscustomobject]@{ Reading = 2 }; [pscustomobject]@{ Reading = 3 }", 2)]
    [InlineData("if ($mode) { if (!$mode) { return }; [pscustomobject]@{ Reading = 1 } } elseif ($alternate) { [pscustomobject]@{ Reading = 2 } }; [pscustomobject]@{ Reading = 3 }", 2)]
    [InlineData("return; [pscustomobject]@{ Reading = 1 }", 0)]
    [InlineData("if ($mode) { return } else { return }; [pscustomobject]@{ Reading = 1 }", 0)]
    public void CardinalitySeparatesReturningPathsFromThoseThatReachLaterOutput(string source, int maximum)
    {
        var body = Parser.ParseInput(source, out _, out var errors);
        Assert.Empty(errors);
        var output = SourceRecordOutput.Read(body, Token);
        if (maximum == 0) Assert.Null(output);
        else
        {
            Assert.Equal(maximum, output!.MaxRecords);
            Assert.Equal("Reading", Assert.Single(output.Record.Members).Key);
        }
    }

    [Fact]
    public async Task ModuleConditionalFieldsMatchPowerShellOutputsAndRetireWhenEitherBranchChanges()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(files.ModulePath, ConditionalProducer, Token);
        var request = files.Request(Import + "(Get-PsaBranchReading -Band Ridge).Survey.Metrics[0].Sig^Old");
        await using var completion = new PowerShellSession("conditional-module-completion");
        var row = Assert.Single(await completion.CompleteEditorAsync(request, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.Empty(completion.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaBranchReading", CommandTypes.Function, false));

        await using var native = new PowerShellSession("real-conditional-module");
        var path = files.ModulePath.Replace("'", "''", StringComparison.Ordinal);
        var records = await ReadOutputAsync(native, $"Import-Module -Name '{path}'; " +
            "(Get-PsaBranchReading -Band Ridge).Survey.Metrics[0].SignalDb; " +
            "(Get-PsaBranchReading -Band Harbor).Survey.Metrics[0].SignalDb; Get-PsaBranchReading -Band ''");
        Assert.Equal(new object?[] { 42, 19 }, records);

        var last = ConditionalProducer.LastIndexOf("SignalDb", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.ModulePath, ConditionalProducer.Remove(last, "SignalDb".Length).Insert(last, "SignalStrength"), Token);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await completion.CompleteEditorAsync(request, Token), IsRecord);
        var root = files.Request(Import + "Get-PsaBranchReading -Band Ridge | Select-Object -Property ^");
        Assert.Equal(["Band", "Survey"], (await completion.CompleteEditorAsync(root, Token)).Where(IsRecord).Select(item => item.ListItemText));
    }

    [Fact]
    public async Task SwitchModuleCompletionsAgreeWithNativeOutputWithoutRunningOrImportingDuringCompletion()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(files.ModulePath, SwitchProducer, Token);
        await using var completion = new PowerShellSession("switch-source-completion");
        var request = files.Request(Import + "Get-PsaSwitchReading -Band Harbor | Where-Object { $_.Survey.Metrics[0].^ -eq 20 }");
        var member = Assert.Single(await completion.CompleteEditorAsync(request, Token), IsRecord);
        Assert.Equal("SignalDb", member.CompletionText);
        Assert.Equal(0, member.ReplacementLength);
        Assert.Equal(request.CaretOffset, member.ReplacementIndex);
        Assert.Empty(completion.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaSwitchReading", CommandTypes.Function, false));

        await using var native = new PowerShellSession("native-switch-output");
        var path = files.ModulePath.Replace("'", "''", StringComparison.Ordinal);
        var records = await ReadOutputAsync(native, $"Import-Module -Name '{path}'; " +
            "Get-PsaSwitchReading -Band Ignore,Harbor,Ridge,Ignore,Harbor | ForEach-Object { $_.Survey.Metrics[0].SignalDb }");
        Assert.Equal(new object?[] { 19, 42 }, records);

        await File.WriteAllTextAsync(files.ModulePath,
            SwitchProducer.Replace("SignalDb = 19", "SignalStrength = 19", StringComparison.Ordinal), Token);
        Assert.False(await member.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await completion.CompleteEditorAsync(request, Token), IsRecord);
    }

    [Fact]
    public async Task ARepairedEmptyMemberMustNotHideOtherParseErrors()
    {
        var (text, caret) = RemoveMarker(SwitchProducer + "\nGet-PsaSwitchReading | Where-Object { $_.Survey.Metrics[0].^ -ge 30 }\nif (");
        await using var session = new PowerShellSession("invalid-switch-caller");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Fact]
    public async Task CheckedInForEachDemoCompletesTheFilterAndProducesTheMatchingStation()
    {
        var demo = await File.ReadAllTextAsync(Path.Combine(TestPaths.FindRepoRoot(),
            "scripts", "66u-Foreach-Record-Completion-Demo.ps1"), Token);
        var (text, caret) = RemoveMarker(demo.Replace("$relay.Survey.Readings[0].SignalDb", "$relay.Survey.Readings[0].Sig^Typo",
            StringComparison.Ordinal));
        await using var session = new PowerShellSession("foreach-record-demo");
        var row = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.Equal("SigTypo", text.Substring(row.ReplacementIndex, row.ReplacementLength));
        var filtered = Assert.IsType<PSObject>(Assert.Single(await ReadOutputAsync(session, demo)));
        Assert.Equal("Alder Bay", filtered.Properties["Station"].Value);
    }

    [Fact]
    public async Task CheckedInDemoShowsNestedCompletionBeforeTheRegionRuns()
    {
        var demo = await File.ReadAllTextAsync(Path.Combine(TestPaths.FindRepoRoot(),
            "scripts", "66s-Nested-Record-Completion-Demo.ps1"), Token);
        var (text, caret) = RemoveMarker(demo.Replace("Readings[0].SignalDb", "Readings[0].Sig^Typo", StringComparison.Ordinal));
        await using var session = new PowerShellSession("nested-demo");
        var row = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.Equal("SigTypo", text.Substring(row.ReplacementIndex, row.ReplacementLength));
    }

    [Fact]
    public async Task CheckedInConditionalDemoCompletesBeforeExecutionAndReturnsTheNativeReading()
    {
        var demo = await File.ReadAllTextAsync(Path.Combine(TestPaths.FindRepoRoot(),
            "scripts", "66t-Conditional-Record-Completion-Demo.ps1"), Token);
        var (text, caret) = RemoveMarker(demo.Replace("$reading.Survey.Metrics[0].SignalDb",
            "$reading.Survey.Metrics[0].Sig^Typo", StringComparison.Ordinal));
        await using var session = new PowerShellSession("conditional-record-demo");
        var row = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.Equal("SigTypo", text.Substring(row.ReplacementIndex, row.ReplacementLength));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PSADemoRelayReading", CommandTypes.Function, false));
        Assert.Equal(19, Assert.Single(await ReadOutputAsync(session, demo)));
    }

    [Theory]
    [InlineData("(Get-PsaRelaySurvey).Survey['Relay''s status'].Firm^")]
    [InlineData("(Get-PsaRelaySurvey | Select-Object -First 1)[1].Survey.Readings[0].Sig^")]
    [InlineData("@(Get-PsaRelaySurvey | Select-Object -First 1).Survey['Relay''s status'].Firm^")]
    [InlineData("$report = Get-PsaRelaySurvey\n$report.Survey.Readings[$index].Sig^")]
    [InlineData("$report = Get-PsaRelaySurvey\n$report.Survey.Readings[7].Sig^")]
    [InlineData("$report = Get-PsaRelaySurvey\n$report.Survey.Contains('Readings').Sig^")]
    [InlineData("$report = Get-PsaRelaySurvey\n$report.Survey[$key].Sig^")]
    [InlineData("$report = Get-PsaRelaySurvey\n$report.Survey.Readings = @()\n$report.Survey.Readings[0].Sig^")]
    [InlineData("Get-PsaRelaySurvey | Where-Object { $_ = $alternate; $_.Survey.Readings[0].Sig^ }")]
    public async Task NestedCompletionDoesNotGuessDynamicPathsOrRuntimeChanges(string query)
    {
        var (text, caret) = RemoveMarker(NestedProducer + "\n\n" + query);
        await using var session = new PowerShellSession("unverified-nested-draft-record");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Fact]
    public async Task NestedModuleFieldsMatchBothPipelineRecordsAndRecaptureAfterSourceChanges()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(files.ModulePath, NestedProducer, Token);
        var request = files.Request(Import + "$report = Get-PsaRelaySurvey\n$report[0].Survey.Readings[0].Sig^Typo");
        await using var editor = new PowerShellSession("nested-module-record");
        var row = Assert.Single(await editor.CompleteEditorAsync(request, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.Equal("SigTypo", request.Caller.Text.Substring(row.ReplacementIndex, row.ReplacementLength));
        Assert.StartsWith("Source record output: Route.psm1", row.ToolTip);
        Assert.Empty(editor.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRelaySurvey", CommandTypes.Function, false));
        var proof = Assert.IsAssignableFrom<IDefinitionDiskWitness>(row.SourceDiskWitness);
        Assert.True(await proof.IsCurrentAsync(Token));

        await using var native = new PowerShellSession("native-nested-module-record");
        var path = files.ModulePath.Replace("'", "''", StringComparison.Ordinal);
        var output = await ReadOutputAsync(native,
            $"Import-Module -Name '{path}'; Get-PsaRelaySurvey | ForEach-Object {{ $_.Survey.Readings[0].{row.CompletionText} }}");
        Assert.Equal(new object?[] { 42, 43 }, output);

        var last = NestedProducer.LastIndexOf("SignalDb", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.ModulePath, NestedProducer.Remove(last, "SignalDb".Length).Insert(last, "SignalStrength"), Token);
        Assert.False(await proof.IsCurrentAsync(Token));
        var mismatch = files.Request(Import + "$report = Get-PsaRelaySurvey\n$report[0].Survey.Readings[1].Sig^Typo");
        Assert.DoesNotContain(await editor.CompleteEditorAsync(mismatch, Token), IsRecord);
        Assert.Contains(await editor.CompleteEditorAsync(request, Token), item => IsRecord(item) && item.CompletionText == "SignalDb");

        // A variable emitted before the literal records can shift every subsequent slot.
        await File.WriteAllTextAsync(files.ModulePath, NestedProducer.Replace("Readings = @(",
            "Readings = @(\n    $extraReadings", StringComparison.Ordinal), Token);
        Assert.DoesNotContain(await editor.CompleteEditorAsync(request, Token), IsRecord);
        var outer = files.Request(Import + "$report = Get-PsaRelaySurvey\n$report[0].Sur^Typo");
        Assert.Contains(await editor.CompleteEditorAsync(outer, Token), item => IsRecord(item) && item.CompletionText == "Survey");
    }

    [Fact]
    public async Task ModuleFieldsMatchLivePowerShellAndTheWitnessRetiresOnSourceChange()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await File.WriteAllTextAsync(files.ModulePath, ModuleProducer, Token);
        var request = files.Request(Import + "Get-PsaTowerReading | Sort-Object -Property Zone | Select-Object -Property ^");
        await using var editor = new PowerShellSession("passive-record-output");
        var result = (await editor.CompleteEditorAsync(request, Token)).Where(IsRecord).ToArray();
        Assert.NotEmpty(result);
        Assert.All(result, row => Assert.StartsWith("Source record output: Route.psm1", row.ToolTip));
        Assert.Empty(editor.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaTowerReading", CommandTypes.Function, false));

        await using var native = new PowerShellSession("actual-native-record-output");
        var quotedPath = files.ModulePath.Replace("'", "''", StringComparison.Ordinal);
        var output = await ReadOutputAsync(native, $"Import-Module -Name '{quotedPath}'; Get-PsaTowerReading");
        var records = output.Select(Assert.IsType<PSObject>).ToArray();
        Assert.Equal(2, records.Length);
        foreach (var record in records)
            Assert.Equal(record.Properties.Select(member => member.Name).Order(StringComparer.OrdinalIgnoreCase), result.Select(row => row.ListItemText));
        Assert.True(await result[0].SourceDiskWitness!.IsCurrentAsync(Token));
        await File.WriteAllTextAsync(files.ModulePath, ModuleProducer.Replace("SignalDb", "PowerDb", StringComparison.Ordinal), Token);
        Assert.False(await result[0].SourceDiskWitness!.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task NestedManifestExportsSupplyRecordFieldsThroughAQualifiedAlias()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var leaf = await WorkspaceModuleNestedTests.WriteManifestFixtureAsync(files,
            "@{ ModuleName = './Parts/Ridge.psd1'; RequiredVersion = '2.1' }");
        await File.WriteAllTextAsync(leaf,
            ModuleProducer.Replace("Get-PsaTowerReading", "Get-PsaRidgeReading", StringComparison.Ordinal) +
            "\nSet-Alias psaridge Get-PsaRidgeReading\nExport-ModuleMember -Function Get-PsaRidgeReading -Alias psaridge", Token);
        var request = files.Request("Import-Module -Name \"$PSScriptRoot/Network.psd1\"\n" +
            "$readings = Network\\psaridge | Sort-Object -Property Zone\n$readings[0].^");
        await using var session = new PowerShellSession("nested-manifest-record-output");
        var fields = (await session.CompleteEditorAsync(request, Token)).Where(IsRecord).ToArray();
        Assert.Equal(["'Relay''s Station'", "SignalDb", "Zone"], fields.Select(field => field.CompletionText));
        Assert.All(fields, field => Assert.StartsWith("Source record output: Parts/Ridge.psm1", field.ToolTip));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("psaridge", CommandTypes.Alias, false));
        var witness = fields[0].SourceDiskWitness!;
        Assert.True(await witness.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(Path.ChangeExtension(leaf, ".psd1"), "\n# manifest changed", Token);
        Assert.False(await witness.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FollowsACompanionScriptOrDotSourcedHelper(bool companion)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var helper = Path.Combine(files.Root, "Readings.ps1");
        await File.WriteAllTextAsync(helper, companion
            ? "param()\nreturn [pscustomobject]@{ SignalDb = 7 }"
            : ModuleProducer, Token);
        var use = companion ? "$x = & \"$PSScriptRoot/Readings.ps1\"\n$x.Sig^Typo"
            : ". \"$PSScriptRoot/Readings.ps1\"\nGet-PsaTowerReading | Select-Object -Property Sig^Typo";
        var request = files.Request(use);
        await using var session = new PowerShellSession("companion-record-output");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.StartsWith("Source record output: Readings.ps1", row.ToolTip);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FollowsANestedResultFromAVerifiedCompanionScriptOrDotSourcedHelper(bool companion)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var helper = Path.Combine(files.Root, "Readings.ps1");
        await File.WriteAllTextAsync(helper, companion
            ? "param()\n[pscustomobject]@{ Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 42 }) } }"
            : NestedProducer, Token);
        var use = companion ? "(& \"$PSScriptRoot/Readings.ps1\").Survey.Readings[0].Sig^Typo"
            : ". \"$PSScriptRoot/Readings.ps1\"\n(Get-PsaRelaySurvey)[0].Survey.Readings[0].Sig^Typo";
        var request = files.Request(use);
        await using var session = new PowerShellSession("nested-companion-record-output");
        var row = Assert.Single(await session.CompleteEditorAsync(request, Token), IsRecord);
        Assert.Equal("SignalDb", row.CompletionText);
        Assert.Equal("SigTypo", request.Caller.Text.Substring(row.ReplacementIndex, row.ReplacementLength));
        Assert.StartsWith("Source record output: Readings.ps1", row.ToolTip);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRelaySurvey", CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("Get-PsaTowerReading | Select-Object -Property Zone | Group-Object -Property Sig^")]
    [InlineData("Get-PsaTowerReading | ForEach-Object { $_ } | Group-Object -Property Sig^")]
    [InlineData("Get-PsaTowerReading | Select-Object -InputObject $null | Group-Object -Property Sig^")]
    [InlineData("function Sort-Object {}\nGet-PsaTowerReading | Sort-Object | Select-Object -Property Sig^")]
    [InlineData("$tower = Get-PsaTowerReading\n$tower.SignalDb = 7\n$tower.Sig^")]
    [InlineData("[string]$tower = ''\n$tower = Get-PsaTowerReading\n$tower.Sig^")]
    public async Task DoesNotClaimFieldsAcrossUnknownTransformationsOrReceiverWrites(string query)
    {
        var (text, caret) = RemoveMarker(CallerFunction + query);
        await using var session = new PowerShellSession("unverified-record-output");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Theory]
    [InlineData("Write-Output 'unrelated output'; [pscustomobject]@{ SignalDb = 7 }")]
    [InlineData("[pscustomobject]@{ SignalDb = 7 }; [pscustomobject]@{ SignalPower = 8; Region = 'East' }")]
    [InlineData("[pscustomobject]@{ SignalDb = (Get-Item /) }")]
    [InlineData("[pscustomobject]@{ SignalDb = 7; PSTypeName = 'Tower' }")]
    [InlineData("if (Get-Date) { [pscustomobject]@{ SignalDb = 7 } }")]
    [InlineData("if ($true) { [pscustomobject]@{ SignalDb = 7 } } else { Write-Output 'Other possible output' }")]
    [InlineData("if ($false) { [pscustomobject]@{ SignalDb = 7 } } else { [pscustomobject]@{ Band = 'Ridge' } }")]
    [InlineData("if ($unknown.Value) { [pscustomobject]@{ SignalDb = 7 } }")]
    [InlineData("if ($true) { [pscustomobject]@{ SignalDb = 7 }; return 'not a record' }")]
    public async Task DoesNotInferAnUnprovedProducerBody(string body)
    {
        var (text, caret) = RemoveMarker("function Get-PsaTowerReading { " + body + " }\n(Get-PsaTowerReading).Sig^");
        await using var session = new PowerShellSession("unverified-body");
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    [Theory]
    [InlineData("function Sort-Object {}")]
    [InlineData("function Get-PsaTowerReading {}")]
    [InlineData("$PSDefaultParameterValues['Sort-Object:InputObject'] = 7")]
    public async Task RetiresARecordSuggestionWhenTheLiveBindingChanges(string change)
    {
        var (text, caret) = RemoveMarker(CallerFunction + "Get-PsaTowerReading | Sort-Object -Property Zone | Select-Object -Property Sig^Typo");
        await using var session = new PowerShellSession("bound-record-output");
        var result = Assert.Single(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
        Assert.True(await result.SourceDiskWitness!.IsCurrentAsync(Token));
        await ReadOutputAsync(session, change);
        Assert.False(await result.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(text, caret, Token), IsRecord);
    }

    internal static bool IsRecord(CompletionItem row) => row.ToolTip.StartsWith("Source record output:", StringComparison.Ordinal);

    private static (string Text, int Caret) RemoveMarker(string text)
    {
        var index = text.IndexOf('^');
        return (text.Remove(index, 1), index);
    }

    private static async Task<IReadOnlyList<object?>> ReadOutputAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var evt in events.ReadAllAsync(Token))
        {
            Assert.True(evt is not ErrorReceivedEvent, evt is ErrorReceivedEvent error ? error.Text : null);
            if (evt is ExecutionCompletedEvent completed) return completed.Summary.OutputObjects;
        }
        throw new InvalidOperationException("PowerShell did not complete.");
    }
}
