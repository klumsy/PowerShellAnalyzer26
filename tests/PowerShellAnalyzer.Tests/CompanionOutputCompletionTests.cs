using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CompanionOutputCompletionTests
{
    internal const string Producer = """
        [OutputType([System.IO.FileInfo])]
        param([string] $Station)
        [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'ran.txt'), 'ran')
        [System.IO.FileInfo]::new($PSCommandPath)
        """;
    private const string Call = WorkspaceScriptInvocationTests.Call;

    [Theory]
    [InlineData("$route = " + Call + "; $route.Ext^Typo", "ExtTypo", "Extension")]
    [InlineData("(" + Call + " -Station 'North').Op^Typo", "OpTypo", "OpenRead(")]
    [InlineData("$route = " + Call + "\n$route.^", "", "Extension")]
    [InlineData(Call + " | Select-Object -Property Name,Ext^Typo", "ExtTypo", "Extension")]
    [InlineData(Call + " | Where-Object { $_.Ex^Typo -eq '.ps1' }", "ExTypo", "Extension")]
    [InlineData(Call + " | ForEach-Object -ThrottleLimit 2 -Parallel { $value = $_.Ex^Typo; $value }", "ExTypo", "Extension")]
    [InlineData(Call + " | Group-Object -Property ^", "", "Extension")]
    public async Task CompletesTheCompanionResultBeforeExecutingTheTarget(string marked, string replaced, string expected)
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.Target, Producer, token);
        await using var session = new PowerShellSession("companion output");
        var request = files.Request(marked);
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), item => item.CompletionText == expected);
        Assert.StartsWith("Declared output: jobs/Route plan.ps1", row.ToolTip);
        Assert.Equal(replaced, request.Caller.Text.Substring(row.ReplacementIndex, row.ReplacementLength));
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.False(File.Exists(files.ExecutionMarker));
    }

    [Fact]
    public async Task RelativeAndAbsoluteCallsUseTheExactLiveBindingAndOpenDraft()
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.Target, Producer, token);
        await using var session = new PowerShellSession("companion output path witness");
        await ExecuteAsync(session, $"Set-Location -LiteralPath '{Quote(files.Root)}'", token);
        var relative = files.Request("(& './jobs/Route plan.ps1').Ext^Typo");
        var fromDisk = Assert.Single(await session.CompleteEditorAsync(relative, token), IsDeclared);
        Assert.True(await fromDisk.SourceDiskWitness!.IsCurrentAsync(token));

        await ExecuteAsync(session, $"Set-Location -LiteralPath '{Quote(Path.GetDirectoryName(files.Target)!)}'", token);
        Assert.False(await fromDisk.SourceDiskWitness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(relative, token), IsDeclared);

        var draft = new WorkspaceScriptSnapshot(files.Target, "[OutputType([datetime])]\nparam()\nthrow 'Do not run'", 7);
        var absolute = $"& '{Quote(files.Target)}'";
        var request = files.Request($"({absolute}).Da^Typo", draft);
        var fromDraft = await session.CompleteEditorAsync(request, token);
        Assert.Contains(fromDraft, item => IsDeclared(item) && item.CompletionText == "Day");
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request($"({absolute}).Da^Typo"), token), IsDeclared);
        var witness = Assert.Single(fromDraft, item => item.CompletionText == "Day").SourceDiskWitness!;
        Assert.True(await witness.IsCurrentAsync(token));
        await ExecuteAsync(session, $"Set-Alias -Name '{Quote(files.Target)}' -Value Write-Output", token);
        Assert.False(await witness.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), IsDeclared);
        Assert.False(File.Exists(files.ExecutionMarker));
    }

    [Theory]
    [InlineData("(. \"$PSScriptRoot/jobs/Route plan.ps1\").Ex^")]
    [InlineData("(& \"$PSScriptRoot/jobs/$route.ps1\").Ex^")]
    [InlineData("$PSScriptRoot = 'different'\n(" + Call + ").Ex^")]
    [InlineData("Invoke-PossibleRebind\n(" + Call + ").Ex^")]
    [InlineData("if ($true) { (" + Call + ").Ex^ }")]
    [InlineData(Call + " | ForEach-Object { $_ } | Select-Object -Property Ex^")]
    [InlineData("(" + Call + " @splat).Ex^")]
    public async Task DoesNotProjectAnUnprovedResultProducer(string marked)
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.Target, Producer, token);
        await using var session = new PowerShellSession("unverified companion output");
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(marked), token), IsDeclared);
        Assert.False(File.Exists(files.ExecutionMarker));
    }

    [Fact]
    public async Task RequiresASinglePublicOutputTypeAndRetiresDiskAndReceiverChanges()
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.Target, Producer, token);
        await using var session = new PowerShellSession("companion output retirement");
        var request = files.Request("$route = " + Call + "; $route.Ext^Typo");
        var row = Assert.Single(await session.CompleteEditorAsync(request, token), IsDeclared);
        await File.WriteAllTextAsync(files.Target, Producer.Replace("[System.IO.FileInfo]", "[System.IO.FileInfo], [datetime]",
            StringComparison.Ordinal), token);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), IsDeclared);
        await File.WriteAllTextAsync(files.Target, Producer, token);
        row = Assert.Single(await session.CompleteEditorAsync(request, token), IsDeclared);
        await ExecuteAsync(session, "$route = 'a live receiver'", token);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, token), IsDeclared);
        Assert.False(File.Exists(files.ExecutionMarker));
    }

    private static string Quote(string path) => path.Replace("'", "''", StringComparison.Ordinal);
    private static bool IsDeclared(CompletionItem item) => item.ToolTip.StartsWith("Declared output:", StringComparison.Ordinal);

    private static async Task ExecuteAsync(PowerShellSession session, string command, CancellationToken token)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(command), token);
        await foreach (var item in events.ReadAllAsync(token)) Assert.IsNotType<ErrorReceivedEvent>(item);
    }
}
