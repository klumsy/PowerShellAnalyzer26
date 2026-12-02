using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceScriptModuleRequirementsTests
{
    internal const string Relative = "#Requires -Modules './Network.psd1'";
    internal const string Module = WorkspaceModuleRequirementsTests.Module;
    internal const string Command = WorkspaceModuleRequirementsTests.Command;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("leading")]
    [InlineData("later")]
    [InlineData("function")]
    [InlineData("version and GUID")]
    [InlineData("literal list")]
    [InlineData("using and requires")]
    public async Task SameExportsAndLiteralArgumentAsTheNativeRequiredScript(string layout)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var source = await WorkspaceModuleRequirementsTests.WriteFixtureAsync(files, Token);
        var caller = Path.Combine(Directory.CreateDirectory(Path.Combine(files.Root, "Sources")).FullName, "Run.ps1");
        await File.WriteAllTextAsync(caller, "# On disk", Token);
        await using var session = new PowerShellSession("script-requirements");
        await SetLocationAsync(session, files.Root);

        var relative = layout switch
        {
            "version and GUID" => "#Requires -Modules @{ ModuleName = './Core/SurveyTelemetry.psd1'; " +
                "RequiredVersion = '1.2.0'; GUID = 'bd6214bf-c216-4750-9eae-0ee114949edc' }",
            "literal list" => Relative + ", './Core/SurveyTelemetry.psd1'",
            _ => Relative
        };
        WorkspaceCompletionRequest Request(string call)
        {
            var code = layout switch
            {
                "leading" => "#Requires -Version 7.4 -PSEdition Core\r\n" + relative + "\r\n" + call,
                "later" => call + "\n" + relative,
                "function" => "function Invoke-PSASurvey {\n    " + call + "\n    " + relative + "\n}\nInvoke-PSASurvey",
                "using and requires" => "using module '../Network.psd1'\n" + relative + "\n" + call,
                _ => relative + "\n" + call
            };
            var request = files.Request(code);
            return request with { Caller = request.Caller with { SourcePath = caller } };
        }

        var commands = await session.CompleteEditorAsync(Request(Module + "\\Get-PsaR^"), Token);
        var row = Assert.Single(commands, item => item.CompletionText == $"{Module}\\{Command}");
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        var parameters = await session.CompleteEditorAsync(Request($"{Command} -St^"), Token);
        Assert.Contains(parameters, item => item.CompletionText == "-Station");
        var choices = await session.CompleteEditorAsync(Request($"{Module}\\{Command} -Station 'North^'"), Token);
        var value = Assert.Single(choices, item => item.CompletionText == "'North Lab'");
        Assert.NotNull(value.SourceDiskWitness);

        var signatureRequest = Request($"{Module}\\{Command} -Station 'North ^Lab'");
        var signature = Assert.IsType<CommandSignatureHelp>(await SignatureAsync(session, signatureRequest));
        Assert.Equal(Module, signature.ModuleName);
        Assert.Equal(WorkspaceModuleRequirementsTests.SourcePath, signature.SourceFileName);
        var definitionRequest = Request($"{Module}\\checkPsa^Station");
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(definitionRequest, Token));
        Assert.Equal((source, Command), (definition.Target.SourcePath, definition.Name));
        Assert.False(definition.IsLoaded);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));

        var callSource = new WorkspaceSource(caller, "Sources/Run.ps1", signatureRequest.Caller.Text, null);
        var declaration = new WorkspaceSource(source, WorkspaceModuleRequirementsTests.SourcePath, WorkspaceModuleRequirementsTests.ModuleSource, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Root, callSource,
            callSource.Text.IndexOf(Command, StringComparison.Ordinal), new([callSource, declaration], 0, false), []), Token));
        Assert.Equal(new[] { declaration, callSource }, references.Entries.Select(entry => entry.Source));

        await File.WriteAllTextAsync(caller, signatureRequest.Caller.Text, Token);
        Assert.Equal(["North Lab"], await ExecuteAsync(session, $"& '{Escape(caller)}'"));
    }

    [Fact]
    public async Task ProviderLocationAndDiskWitnessRetireWithoutChangingTheCallerOrModule()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleRequirementsTests.WriteFixtureAsync(files, Token);
        var elsewhere = Directory.CreateDirectory(Path.Combine(files.Root, "Elsewhere")).FullName;
        await using var session = new PowerShellSession("script-requirements-location");
        await SetLocationAsync(session, files.Root);
        var query = files.Request(Relative + $"\n{Module}\\{Command} -Station 'North ^Lab'");
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(Relative + $"\n{Module}\\Get-Psa^RequiredCheckpoint"), Token));
        var signature = Assert.IsType<CommandSignatureHelp>(await SignatureAsync(session, query));
        Assert.True(await definition.DiskWitness.IsCurrentAsync(Token));

        await SetLocationAsync(session, elsewhere);
        Assert.False(await definition.DiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.Null(await SignatureAsync(session, query));
        await SetLocationAsync(session, files.Root);
        await SetLocationAsync(session, "Env:");
        Assert.Null(await SignatureAsync(session, query));

        var absolute = files.Request($"#Requires -Modules '{Escape(files.ManifestPath)}'\n{Module}\\{Command} -Station 'North ^Lab'");
        var absoluteHelp = Assert.IsType<CommandSignatureHelp>(await SignatureAsync(session, absolute));
        await SetLocationAsync(session, elsewhere);
        Assert.True(await absoluteHelp.SourceDiskWitness!.IsCurrentAsync(Token));
        var nested = Path.Combine(files.Root, WorkspaceModuleRequirementsTests.ManifestPath);
        await File.AppendAllTextAsync(nested, "\n# External change", Token);
        Assert.False(await absoluteHelp.SourceDiskWitness.IsCurrentAsync(Token));
        await SetLocationAsync(session, "Env:");
        await File.WriteAllTextAsync(files.CallerPath, absolute.Caller.Text, Token);
        Assert.Equal(["North Lab"], await ExecuteAsync(session, $"& '{Escape(files.CallerPath)}'"));
    }

    [Theory]
    [InlineData("@'\n#Requires -Modules './Network.psd1'\n'@\n")]
    [InlineData("<#\n#Requires -Modules './Network.psd1'\n#>\n")]
    [InlineData("#Requires -Modules $modulePath\n")]
    [InlineData("#Requires -Modules SurveyTelemetry\n")]
    [InlineData("#Requires -Modules 'SurveyTelemetry.psd1'\n")]
    [InlineData("#Requires -Modules './Network.psd1'\n#Requires -PSEdition Desktop\n")]
    [InlineData("#Requires -Modules './Network.psd1'\n#Requires -Version 99.0\n")]
    [InlineData("#Requires -Modules './Network.psd1'\n#Requires -RunAsAdministrator\n")]
    public async Task InertOrUnsupportedRequirementsDoNotSupplyStaticExports(string source)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleRequirementsTests.WriteFixtureAsync(files, Token);
        await using var session = new PowerShellSession("unsupported-script-requirements");
        await SetLocationAsync(session, files.Root);
        Assert.Null(WorkspaceModuleCompletion.MaskWorkspacePreamble(source));
        var definition = await session.GetWorkspaceModuleDefinitionAsync(files.Request(source + $"{Module}\\Get-Psa^RequiredCheckpoint"), Token);
        Assert.Null(definition);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));
    }

    [Fact]
    public async Task NestedScopeDoesNotInheritARequirementPastUnverifiedCallerCode()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleRequirementsTests.WriteFixtureAsync(files, Token);
        await using var session = new PowerShellSession("script-requirements-outer-scope");
        await SetLocationAsync(session, files.Root);
        var text = Relative + $"\nfunction Invoke-Local {{ {Module}\\Get-Psa^RequiredCheckpoint }}\nRemove-Module {Module}\nInvoke-Local";
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(text), Token));
    }

    internal static async Task SetLocationAsync(PowerShellSession session, string path) =>
        Assert.Empty(await ExecuteAsync(session, $"Set-Location -LiteralPath '{Escape(path)}' -ErrorAction Stop"));

    private static Task<CommandSignatureHelp?> SignatureAsync(PowerShellSession session, WorkspaceCompletionRequest request) =>
        session.GetEditorCommandSignatureHelpAsync(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token);

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }

    private static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);
}
