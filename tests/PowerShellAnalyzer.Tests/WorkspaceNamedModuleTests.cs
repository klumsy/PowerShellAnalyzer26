using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

[Collection("Named module environment")]
public sealed class WorkspaceNamedModuleTests
{
    internal const string Module = "PsaWorkspaceTelemetry";
    internal const string Command = "Get-PsaNamedCheckpoint";
    internal const string Guid = "bd6214bf-c216-4750-9eae-0ee114949edc";
    internal const string Current = "2.0.0";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Import-Module PsaWorkspaceTelemetry", Current)]
    [InlineData("Import-Module -Name 'PsaWorkspaceTelemetry' -Force", Current)]
    [InlineData("using module 'PsaWorkspaceTelemetry'", Current)]
    [InlineData("using `\r\nmodule @{\r\nModuleName='PsaWorkspaceTelemetry'\r\nRequiredVersion='1.0.0'\r\n}", "1.0.0")]
    [InlineData("using module @{ModuleName='PsaWorkspaceTelemetry'; ModuleVersion='1.0.0'; MaximumVersion='1.9.9'; GUID='" + Guid + "'};", "1.0.0")]
    [InlineData("using namespace System.Text; using module @{ModuleName='PsaWorkspaceTelemetry'; RequiredVersion='1.0.0'}; using namespace System.IO", "1.0.0")]
    [InlineData("using module @{ModuleName='./Modules/" + Module + "/1.0.0/" + Module + ".psd1'; RequiredVersion='1.0.0'}", "1.0.0")]
    [InlineData("#requires -Modules PsaWorkspaceTelemetry", Current)]
    [InlineData("Import-Module -FullyQualifiedName @{ModuleName='PsaWorkspaceTelemetry'; RequiredVersion='1.0.0'}", "1.0.0")]
    [InlineData("#requires -Modules @{ModuleName='PsaWorkspaceTelemetry'; ModuleVersion='1.0.0'; MaximumVersion='1.9.9'; GUID='" + Guid + "'}", "1.0.0")]
    [InlineData("Import-Module \"$PSScriptRoot/Parent.psd1\"", "1.0.0")]
    public async Task FollowsTheSameNamedSourceAndVersionAsNativePowerShell(string preamble, string version)
    {
        using var files = new Fixture();
        using var environment = new ModuleEnvironment();
        await using var session = new PowerShellSession("workspace-named-module");
        environment.Use(files.ModuleRoot);
        var relativeSpecification = preamble.Contains("ModuleName='./Modules/", StringComparison.Ordinal);
        if (relativeSpecification) await ChangeLocationAsync(files.Files.Root);
        var source = files.Source(version);
        const string call = Module + "\\" + Command;
        WorkspaceCompletionRequest Request(string invocation) => files.Files.Request(preamble + "\n" + invocation);

        var completions = await session.CompleteEditorAsync(Request(Module + "\\Get-PsaNamedC^"), Token);
        var row = Assert.Single(completions, item => item.CompletionText == call);
        Assert.Contains(version, row.ToolTip);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Contains(await session.CompleteEditorAsync(Request(call + " -Sta^"), Token), item => item.CompletionText == "-Station");
        Assert.Contains(await session.CompleteEditorAsync(Request(call + " -Station Nor^"), Token), item => item.CompletionText == "'North Lab'");

        var signature = Assert.IsType<CommandSignatureHelp>(await SignatureAsync(session, Request(call + " -Station 'North ^Lab'")));
        Assert.Equal(Module, signature.ModuleName);
        Assert.Equal($"Modules/{Module}/{version}/{Module}.psm1", signature.SourceFileName);
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(Request(call + "^"), Token));
        Assert.Equal(source, definition.Target.SourcePath);
        Assert.False(definition.IsLoaded);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));

        var caller = new WorkspaceSource(files.Files.CallerPath, "Caller.ps1", Request(call + " -Station 'North Lab'^ ").Caller.Text, null);
        var declaration = new WorkspaceSource(source, signature.SourceFileName!, await File.ReadAllTextAsync(source, Token), null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Files.Root, caller,
            caller.Text.IndexOf(Command, StringComparison.Ordinal), new([caller, declaration], 0, false), []), Token));
        Assert.Equal(new[] { declaration, caller }, references.Entries.Select(entry => entry.Source));

        await File.WriteAllTextAsync(files.Files.CallerPath, caller.Text, Token);
        if (relativeSpecification)
        {
            await ChangeLocationAsync(files.ModuleRoot);
            Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(Token));
            Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(Request(call + "^"), Token));
            Assert.Empty(await session.CompleteEditorAsync(Request(Module + "\\Get-PsaNamedC^"), Token));
            await ChangeLocationAsync(files.Files.Root);
        }
        Assert.Equal([$"{version}:North Lab"], await ExecuteAsync(session, $"& '{files.Files.CallerPath.Replace("'", "''", StringComparison.Ordinal)}'"));

        async Task ChangeLocationAsync(string folder) => Assert.Empty(await ExecuteAsync(session,
            $"Set-Location -LiteralPath '{folder.Replace("'", "''", StringComparison.Ordinal)}'"));
    }

    [Fact]
    public async Task UnqualifiedPrefixKeepsNativeCommandsAndRebasesTheWorkspaceCandidate()
    {
        using var files = new Fixture();
        using var environment = new ModuleEnvironment();
        await using var session = new PowerShellSession("named-module-unqualified-prefix");
        environment.Use(files.ModuleRoot);
        var request = files.Files.Request($"Import-Module {Module}\nGet-^BadSuffix");
        var rows = await session.CompleteEditorAsync(request, Token);
        var local = Assert.Single(rows, item => item.CompletionText == Command);
        Assert.NotNull(local.SourceDiskWitness);
        var expected = (request.CaretOffset - "Get-".Length, "Get-BadSuffix".Length);
        Assert.Equal(expected, (local.ReplacementIndex, local.ReplacementLength));
        var native = Assert.Single(rows, item => item.CompletionText == "Get-Command");
        Assert.Equal(expected, (native.ReplacementIndex, native.ReplacementLength));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));
    }

    [Fact]
    public async Task RetiresResultsIfLookupChangesBeforeAcceptance()
    {
        using var files = new Fixture();
        using var environment = new ModuleEnvironment();
        await using var session = new PowerShellSession("named-lookup-witness");
        environment.Use(files.ModuleRoot);
        var request = files.Files.Request($"Import-Module {Module}\n{Command}^");
        var first = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(request, Token));
        var signature = Assert.IsType<CommandSignatureHelp>(await SignatureAsync(session,
            files.Files.Request($"Import-Module {Module}\n{Command} -Station ^")));
        Assert.True(await first.DiskWitness.IsCurrentAsync(Token));

        files.WriteVersion("3.0.0");
        Assert.False(await first.DiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        var updated = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(request, Token));
        Assert.Equal(files.Source("3.0.0"), updated.Target.SourcePath);
        var rival = Directory.CreateDirectory(Path.Combine(files.Files.Root, "RivalModules")).FullName;
        environment.Use(files.ModuleRoot, rival);
        Assert.False(await updated.DiskWitness.IsCurrentAsync(Token));

        updated = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(request, Token));
        Directory.CreateDirectory(Path.Combine(rival, Module));
        Assert.False(await updated.DiskWitness.IsCurrentAsync(Token));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(request, Token));
    }

    [Theory]
    [InlineData("Import-Module $name")]
    [InlineData("Import-Module PsaWorkspaceTelemetry -Prefix Changed")]
    [InlineData("Import-Module -FullyQualifiedName @{ModuleName='PsaWorkspaceTelemetry'; RequiredVersion='99.0.0'}")]
    [InlineData("Import-Module -FullyQualifiedName @{ModuleName='PsaWorkspaceTelemetry'; RequiredVersion='2.0.0'; GUID='8c939aec-b7fa-497c-addf-d8a6e7aa3d69'}")]
    [InlineData("$env:PSModulePath = ''; Import-Module PsaWorkspaceTelemetry")]
    public async Task DoesNotGuessUnverifiedImportBindings(string preamble)
    {
        using var files = new Fixture();
        using var environment = new ModuleEnvironment();
        await using var session = new PowerShellSession("unverified-named-import");
        environment.Use(files.ModuleRoot);
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Files.Request(preamble + "\n" + Command + "^"), Token));
    }

    [Theory]
    [InlineData("PsaWorkspaceTelemetry")]
    [InlineData("./PsaWorkspaceTelemetry.psd1")]
    public async Task MissingPinnedVersionDoesNotFallBackToAutoImportingTheInstalledModule(string dependency)
    {
        using var files = new Fixture();
        using var environment = new ModuleEnvironment();
        await using var session = new PowerShellSession("missing-pinned-module");
        environment.Use(files.ModuleRoot);
        var request = files.Files.Request($"using module @{{ ModuleName = '{dependency}'; RequiredVersion = '99.0.0' }}\n{Module}\\Get-PsaNamedC^");
        Assert.Empty(await session.CompleteEditorAsync(request, Token));
        Assert.Empty(await session.CompleteEditorAsync(request.Caller.Text, request.CaretOffset, Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));
    }

    private static Task<CommandSignatureHelp?> SignatureAsync(PowerShellSession session, WorkspaceCompletionRequest request) =>
        session.GetEditorCommandSignatureHelpAsync(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token);

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.False(item is ErrorReceivedEvent, (item as ErrorReceivedEvent)?.Text);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }

    internal sealed class ModuleEnvironment : IDisposable
    {
        private readonly string? _original = Environment.GetEnvironmentVariable("PSModulePath");

        internal void Use(params string[] roots) => Environment.SetEnvironmentVariable("PSModulePath",
            string.Join(Path.PathSeparator, roots));

        public void Dispose() => Environment.SetEnvironmentVariable("PSModulePath", _original);
    }

    internal sealed class Fixture : IDisposable
    {
        internal WorkspaceModuleCompletionTests.Files Files { get; } = new();
        internal string ModuleRoot => Path.Combine(Files.Root, "Modules");
        internal string Source(string version) => Path.Combine(ModuleRoot, Module, version, Module + ".psm1");

        internal Fixture()
        {
            WriteVersion("1.0.0");
            WriteVersion(Current);
            File.WriteAllText(Path.Combine(Files.Root, "Parent.psd1"), $$"""
                @{
                    ModuleVersion = '1.0.0'
                    RequiredModules = @(@{ ModuleName = '{{Module}}'; RequiredVersion = '1.0.0' })
                    FunctionsToExport = @()
                }
                """);
        }

        internal void WriteVersion(string version)
        {
            var source = Source(version);
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, $$"""
                function {{Command}} {
                    [CmdletBinding()]
                    param([ValidateSet('North Lab', 'West Bay')][string] $Station)
                    '{{version}}:' + $Station
                }
                Export-ModuleMember -Function {{Command}}
                """);
            File.WriteAllText(Path.ChangeExtension(source, ".psd1"), $$"""
                @{
                    RootModule = '{{Module}}.psm1'
                    ModuleVersion = '{{version}}'
                    GUID = '{{Guid}}'
                    FunctionsToExport = '{{Command}}'
                    CmdletsToExport = @()
                    AliasesToExport = @()
                }
                """);
        }

        public void Dispose() => Files.Dispose();
    }
}

[CollectionDefinition("Named module environment", DisableParallelization = true)]
public sealed class NamedModuleEnvironmentCollection;
