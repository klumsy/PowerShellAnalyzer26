using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DotSourcedDefinitionTests
{
    private const string Import = ". \"$PSScriptRoot/Helpers.ps1\"\n";
    private const string Call = "Get-WorkspaceWidget -Name demo";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Import, "")]
    [InlineData(Import + "$items = @(", ")")]
    [InlineData(". \"${PSScriptRoot}/Helpers.ps1\"\r\n", "")]
    [InlineData("function Invoke-Nested {\n" + Import, "\n}")]
    [InlineData("$settings = @{ Name = 'Relay'; Tags = @('East'; 'Indoor'); Alerts = @{ Enabled = $true; Limit = (8) } }\n" + Import + "$options = 'quiet', $null\n", "")]
    [InlineData("function Invoke-Nested {\n$settings = @{ Thresholds = @(5; 10) }\n" + Import + "$name = 'Widget'\n", "\n}")]
    [InlineData("function Invoke-Nested {\nbegin {\n$settings = @{ Site = 'Harbor' }\n" + Import + "}\nprocess {\n$options = @{ Enabled = $false }\n", "\n}\n}")]
    public async Task ResolvesOnlyTheOpenDirtySnapshotWithoutImportingOrRunningIt(string prologue, string tail)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-definition");
        var request = files.Request(prologue + Call + tail);
        var result = Assert.IsType<DotSourcedDefinitionLocation>(await session.GetDotSourcedDefinitionAsync(request, Token));
        Assert.Same(request.OpenScripts[0], result.Target);
        Assert.Equal(7, result.Target.Revision);
        Assert.Equal(DotSourcedDefinitionFiles.Command, result.Name);
        Assert.Equal(result.Target.Text.IndexOf(result.Name, StringComparison.Ordinal), result.NameOffset);
        Assert.Null(await session.GetDotSourcedDefinitionAsync(files.Request(Import + "Get-DiskOnly"), Token));
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request with { OpenScripts = [] }, Token));
        Assert.False(File.Exists(files.ExecutedMarker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            result.Name, CommandTypes.Function, nameIsPattern: false));
    }

    [Theory]
    [InlineData("& \"$PSScriptRoot/Helpers.ps1\"\n" + Call)]
    [InlineData(". './Helpers.ps1'\n" + Call)]
    [InlineData(". \"$(Get-Location)/Helpers.ps1\"\n" + Call)]
    [InlineData(". \"$PSScriptRoot/../Helpers.ps1\"\n" + Call)]
    [InlineData(". \"$PSScriptRoot/sub/Helpers.ps1\"\n" + Call)]
    [InlineData(". \"FileSystem::$PSScriptRoot/Helpers.ps1\"\n" + Call)]
    [InlineData(". \"$PSScriptRoot/Helpers.ps1\" -Switch\n" + Call)]
    [InlineData(". \"$PSScriptRoot/Helpers.ps1\" > out.txt\n" + Call)]
    [InlineData("if ($true) {\n" + Import + "}\n" + Call)]
    [InlineData(Import + "function Invoke-Nested {\n" + Call + "\n}")]
    [InlineData("function Invoke-Nested {\nparam($PSScriptRoot)\n" + Import + Call + "\n}")]
    [InlineData("function Invoke-Nested {\n" + Import + "function Get-WorkspaceWidget {}\n" + Call + "\n}")]
    [InlineData(Import + "if ($true) { " + Call + " }")]
    [InlineData(Import + "$items = @(Set-Alias Get-WorkspaceWidget Get-Item; " + Call + ")")]
    [InlineData(Import + "$items = " + Call + " > out.txt")]
    [InlineData(Import + Call + " | Out-Null")]
    [InlineData(Import + "Set-Alias Get-WorkspaceWidget Get-Item\n" + Call)]
    [InlineData("$PSScriptRoot = 'somewhere'\n" + Import + Call)]
    [InlineData(Import + "$PSDefaultParameterValues = @{ 'Get-WorkspaceWidget:Name' = 'alternate' }\n" + Call)]
    [InlineData(Import + "$ErrorActionPreference = 'Stop'\n" + Call)]
    [InlineData(Import + "$global:options = @{ Name = 'alternate' }\n" + Call)]
    [InlineData(Import + "[string] $options = 'alternate'\n" + Call)]
    [InlineData(Import + "$options = @{ Mode = $(Get-Mode) }\n" + Call)]
    [InlineData(Import + "$options = @{ Mode = $defaults.Mode }\n" + Call)]
    [InlineData(Import + "$options = @{ Mode = \"$name\" }\n" + Call)]
    [InlineData(Import + "$options = @{ Mode = 'safe'; MODE = 'duplicate' }\n" + Call)]
    [InlineData(Import + "$options = @(trap { Set-Alias Get-WorkspaceWidget Get-Item }; 'safe')\n" + Call)]
    [InlineData(Import + "$options = @('safe' > './do-not-write.txt')\n" + Call)]
    [InlineData(Import + "$options = @{ Mode = 'safe' }\n. $unverified\n" + Call)]
    [InlineData(Call + "\n" + Import)]
    [InlineData(Import + "& 'Get-WorkspaceWidget'")]
    public async Task DeclinesCallsOutsideTheVerifiedPrologueAndScope(string caller)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-scope");
        Assert.Null(await session.GetDotSourcedDefinitionAsync(files.Request(caller), Token));
    }

    [Theory]
    [InlineData("function Get-WorkspaceWidget {}\nfunction GET-WORKSPACEWIDGET {}")]
    [InlineData("function script:Get-WorkspaceWidget {}")]
    [InlineData("function Helper { function Get-WorkspaceWidget {} }")]
    [InlineData("if ($true) { function Get-WorkspaceWidget {} }")]
    [InlineData("function Get-WorkspaceWidget {}\nreturn")]
    [InlineData("param($Option)\nfunction Get-WorkspaceWidget {}")]
    [InlineData("function Get-WorkspaceWidget {")]
    [InlineData("function Get-WorkspaceWidget {}; [System.Int32, PsaAbsentAssembly]")]
    [InlineData("$data = @{ Mode = 'safe' }\nfunction Get-WorkspaceWidget {}")]
    [InlineData("#requires -Modules ([System.Int32, PsaAbsentAssembly])\nfunction Get-WorkspaceWidget {}")]
    [InlineData("configuration PsaUnsafe {}\nfunction Get-WorkspaceWidget {}")]
    public async Task DeclinesAmbiguousUnsafeOrNonDeclarativeHelpers(string helper)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-helper");
        Assert.Null(await session.GetDotSourcedDefinitionAsync(files.Request(helper: helper), Token));
    }

    [Fact]
    public async Task NeverLoadsDiscoveryDirectivesFromCallerHelperOrContextMenu()
    {
        using var files = new DotSourcedDefinitionFiles();
        var module = Path.Combine(files.Root, "PsaDefinitionDiscovery.psm1");
        File.WriteAllText(module, $"[IO.File]::WriteAllText('{Escape(files.ExecutedMarker)}', 'loaded')");
        var unsafePrefix = $"using <# separator #> module '{Escape(module)}'\n";
        await using var session = new PowerShellSession("dot-sourced-no-discovery");
        Assert.Null(await session.GetDotSourcedDefinitionAsync(files.Request(unsafePrefix + Import + Call), Token));
        Assert.Null(await session.GetDotSourcedDefinitionAsync(files.Request(helper: unsafePrefix + files.DirtyHelper), Token));
        var menuSource = unsafePrefix + Import + Call;
        Assert.Null(EditorBreakpointTarget.Resolve(menuSource, menuSource.IndexOf(Call, StringComparison.Ordinal), atCaret: true));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Fact]
    public void ParsingBothSnapshotsAndTheContextMenuIsolatesInheritedKeywordCallbacks()
    {
        using var files = new DotSourcedDefinitionFiles();
        const string name = "PsaDefinitionAuditKeyword";
        const string helper = "function Get-WorkspaceWidget { " + name + " {} }";
        var callbacks = 0;
        var keyword = new DynamicKeyword
        {
            Keyword = name, ResourceName = name, ImplementingModule = name,
            BodyMode = DynamicKeywordBodyMode.ScriptBlock, NameMode = DynamicKeywordNameMode.NoName,
            PreParse = _ => { callbacks++; return []; }
        };
        DynamicKeyword.Push();
        try
        {
            DynamicKeyword.AddKeyword(keyword);
            Parser.ParseInput(helper, out _, out _);
            Assert.True(callbacks > 0);
            callbacks = 0;
            var request = files.Request(Import + Call + " $(" + name + " {})", helper);
            Assert.NotNull(DotSourcedDefinitionResolver.Resolve(request, Token));
            Assert.NotNull(EditorBreakpointTarget.Resolve(request.Caller.Text, request.CaretOffset, atCaret: true));
            Assert.Equal(0, callbacks);
            Assert.Same(keyword, DynamicKeyword.GetKeyword(name));
        }
        finally
        {
            DynamicKeyword.Pop();
        }
    }

    [Fact]
    public async Task LiveFunctionsCmdletsAndUnresolvedAliasesWinWithoutFiringLookupHooks()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-live");
        var commands = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        var hookCalls = 0;
        EventHandler<CommandLookupEventArgs> hook = (_, args) =>
        {
            if (args.CommandName.Equals(DotSourcedDefinitionFiles.Command, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref hookCalls);
            }
        };
        commands.PreCommandLookupAction = hook;
        commands.PostCommandLookupAction = hook;
        commands.CommandNotFoundAction = hook;

        var request = files.Request();
        Assert.NotNull(await session.GetDotSourcedDefinitionAsync(request, Token));
        await RunAsync(session, "function Get-WorkspaceWidget {}");
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request, Token));
        await RunAsync(session, "Remove-Item Function:Get-WorkspaceWidget; Set-Alias Get-WorkspaceWidget PsaMissingAliasTarget");
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request, Token));
        await RunAsync(session, "Write-Output 'load utility cmdlet' | Out-Null");
        Assert.Null(await session.GetDotSourcedDefinitionAsync(files.Request(Import + "Write-Output test",
            "function Write-Output {}"), Token));
        Assert.Equal(0, hookCalls);
    }

    [Fact]
    public async Task RejectsWrongFolderDuplicateSnapshotsAndLinkedPaths()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-paths");
        var request = files.Request();
        var other = Directory.CreateDirectory(Path.Combine(files.Root, "workspace-other")).FullName;
        var externalHelper = Path.Combine(other, "Helpers.ps1");
        File.WriteAllText(externalHelper, files.DirtyHelper);
        var external = request.OpenScripts[0] with { SourcePath = externalHelper };
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request with { OpenScripts = [external] }, Token));
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request with { OpenScripts = [request.OpenScripts[0], request.OpenScripts[0]] }, Token));
        var externalCaller = Path.Combine(other, "Main.ps1");
        File.WriteAllText(externalCaller, request.Caller.Text);
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request with
        {
            Caller = request.Caller with { SourcePath = externalCaller }, OpenScripts = [external]
        }, Token));

        var child = Directory.CreateDirectory(Path.Combine(other, "child")).FullName;
        var linkThenParent = Path.Combine(files.Workspace, "link-then-parent");
        TryCreateLink(() => Directory.CreateSymbolicLink(linkThenParent, child));
        var disguised = external with { SourcePath = Path.Combine(linkThenParent, "..", "Helpers.ps1") };
        Assert.Equal(files.Helper, Path.GetFullPath(disguised.SourcePath));
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request with { OpenScripts = [disguised] }, Token));

        File.Delete(files.Helper);
        TryCreateLink(() => File.CreateSymbolicLink(files.Helper, externalHelper));
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request, Token));

        var dirLink = Path.Combine(files.Workspace, "link");
        TryCreateLink(() => Directory.CreateSymbolicLink(dirLink, other));
        Assert.Null(await session.GetDotSourcedDefinitionAsync(request with
        {
            Caller = request.Caller with { SourcePath = Path.Combine(dirLink, "Main.ps1") },
            OpenScripts = [external with { SourcePath = Path.Combine(dirLink, "Helpers.ps1") }]
        }, Token));
    }

    [Fact]
    public async Task DoesNotWaitForOrInspectABusyRunspace()
    {
        using var files = new DotSourcedDefinitionFiles();
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("dot-sourced-busy");
        var events = await session.ExecuteAsync(new ExecutionRequest(barrier.WaitScript), Token);
        try
        {
            await barrier.WaitUntilReachedAsync(Token);
            Assert.Null(await session.GetDotSourcedDefinitionAsync(files.Request(), Token).WaitAsync(TimeSpan.FromSeconds(2), Token));
        }
        finally
        {
            barrier.Release();
        }
        await foreach (var _ in events.ReadAllAsync(Token))
        {
        }
    }

    private static void TryCreateLink(Action create)
    {
        try
        {
            create();
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating test symlinks requires Windows Developer Mode or link privileges.");
        }
    }

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static async Task RunAsync(PowerShellSession session, string source)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(source), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }
}

internal sealed class DotSourcedDefinitionFiles : IDisposable
{
    public const string Command = "Get-WorkspaceWidget";
    public const string MainText = "# Inventory\n. \"$PSScriptRoot/Helpers.ps1\"\nGet-WorkspaceWidget -Name demo";

    public DotSourcedDefinitionFiles()
    {
        Root = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking", $"dot-source-{Guid.NewGuid():N}")).FullName;
        Workspace = Directory.CreateDirectory(Path.Combine(Root, "workspace")).FullName;
        Main = Path.Combine(Workspace, "Main.ps1");
        Helper = Path.Combine(Workspace, "Helpers.ps1");
        ExecutedMarker = Path.Combine(Root, "executed");
        File.WriteAllText(Main, MainText);
        File.WriteAllText(Helper, $"[IO.File]::WriteAllText('{ExecutedMarker.Replace("'", "''")}', 'ran')\nfunction Get-DiskOnly {{}}");
    }

    public string Root { get; }
    public string Workspace { get; }
    public string Main { get; }
    public string Helper { get; }
    public string ExecutedMarker { get; }
    public string DirtyHelper => "# Unsaved workspace helper\r\n# The saved script is different\r\nfunction Get-WorkspaceWidget {\r\n    param($Name)\r\n    throw 'Navigation must not run me'\r\n}";

    public DotSourcedDefinitionRequest Request(string caller = MainText, string? helper = null)
    {
        var use = caller.LastIndexOf(Command, StringComparison.Ordinal);
        if (use < 0)
        {
            use = caller.LastIndexOf('\n') + 1;
        }
        return new(Workspace, new(Main, caller, 3), use + 1, [new(Helper, helper ?? DirtyHelper, 7)]);
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
