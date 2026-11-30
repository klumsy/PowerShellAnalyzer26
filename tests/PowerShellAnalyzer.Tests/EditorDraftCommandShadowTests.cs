using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

[CollectionDefinition("Native completion PATH", DisableParallelization = true)]
public sealed class NativeCompletionPathCollection;

[Collection("Native completion PATH")]
public sealed class EditorDraftCommandShadowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactApplicationAndExternalScriptShadowingDoesNotRunCommandsOrCallLookupHooks(bool externalScript)
    {
        var folder = Directory.CreateTempSubdirectory("psa-draft-native-shadow-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            const string name = "Invoke-PsaNativeShadowProbe";
            var marker = Path.Combine(folder.FullName, "executed");
            var commandPath = Path.Combine(folder.FullName, name + (externalScript ? ".ps1" : OperatingSystem.IsWindows() ? ".cmd" : ""));
            var body = externalScript
                ? $"param([string]$ExternalOnly)\n[IO.File]::WriteAllText('{marker.Replace("'", "''")}', 'ran')"
                : OperatingSystem.IsWindows() ? $"@echo ran>\"{marker}\"" : $"#!/bin/sh\n: > '{marker.Replace("'", "'\\''")}'\n";
            await File.WriteAllTextAsync(commandPath, body, TestContext.Current.CancellationToken);
            if (!OperatingSystem.IsWindows() && !externalScript)
            {
                File.SetUnixFileMode(commandPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            Environment.SetEnvironmentVariable("PATH", folder.FullName + Path.PathSeparator + oldPath);

            using (var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2()))
            {
                runspace.Open();
                var commands = runspace.SessionStateProxy.InvokeCommand;
                var kind = externalScript ? CommandTypes.ExternalScript : CommandTypes.Application;
                Assert.Contains(commands.GetCommands(name, kind, nameIsPattern: false),
                    command => command.CommandType == kind && Path.GetFileName(command.Source) == Path.GetFileName(commandPath));
                var hookCalls = 0;
                commands.PreCommandLookupAction = (_, args) => Count(args);
                commands.PostCommandLookupAction = (_, args) => Count(args);
                commands.CommandNotFoundAction = (_, args) => Count(args);

                Assert.True(PowerShellSession.HasEditorCompletionCommand(commands, name));
                Assert.False(PowerShellSession.HasEditorCompletionCommand(commands, name + "Missing"));
                Assert.Equal(0, hookCalls);
                Assert.False(File.Exists(marker));

                void Count(CommandLookupEventArgs args)
                {
                    if (args.CommandName.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    {
                        hookCalls++;
                    }
                }
            }

            await using var session = new PowerShellSession("editor-draft-native-shadow");
            const string draft = "function " + name + " { param($DraftOnly) }\n";
            var padding = new string(' ', draft.Length - 1) + "\n";
            foreach (var query in new[] { name[..^3], name + " -Dra" })
            {
                var caret = draft.Length + query.Length;
                var native = await session.CompleteAsync(padding + query, caret, TestContext.Current.CancellationToken);
                var editor = await session.CompleteEditorAsync(draft + query, caret, TestContext.Current.CancellationToken);
                if (query == name[..^3])
                {
                    Assert.Contains(native, item => item.CompletionText.StartsWith(name, StringComparison.OrdinalIgnoreCase));
                }
                Assert.DoesNotContain(editor, item => item.CompletionText == "-DraftOnly");
                Assert.Equal(native, editor);
            }
            var hooks = session.NativeRunspace.SessionStateProxy.InvokeCommand;
            var signatureLookupCalls = 0;
            hooks.PreCommandLookupAction = (_, _) => signatureLookupCalls++;
            hooks.PostCommandLookupAction = (_, _) => signatureLookupCalls++;
            hooks.CommandNotFoundAction = (_, _) => signatureLookupCalls++;
            var prefix = "function Outer { " + draft + name + " -DraftOnly ";
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(prefix + "\n}", prefix.Length,
                TestContext.Current.CancellationToken));
            using var files = new DotSourcedDefinitionFiles();
            var caller = ". \"$PSScriptRoot/Helpers.ps1\"\n" + name + " -DraftOnly ";
            var workspace = new WorkspaceSignatureHelpRequest(files.Workspace, new(files.Main, caller, 1), caller.Length,
                [new(files.Helper, draft, 1)]);
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(workspace, TestContext.Current.CancellationToken));
            await File.WriteAllTextAsync(files.Helper, draft, TestContext.Current.CancellationToken);
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(workspace with { OpenScripts = [] },
                TestContext.Current.CancellationToken));
            Assert.Equal(0, signatureLookupCalls);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            folder.Delete(recursive: true);
        }
    }
}
