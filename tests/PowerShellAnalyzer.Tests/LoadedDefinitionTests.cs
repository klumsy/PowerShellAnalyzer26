using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class LoadedDefinitionTests
{
    private const string Name = "Get-PsaLoadedReading";
    private const string Alias = "psaReading";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FindsTheRunspaceFunctionAndAliasWithoutRunningLookupHooksOrImportingAModule()
    {
        using var module = new ModuleFile();
        await using var selected = new PowerShellSession("loaded-definition");
        await using var peer = new PowerShellSession("loaded-definition-peer");
        await ExecuteAsync(selected, $"Import-Module '{Escape(module.Path)}'");
        var lookups = 0;
        var commands = selected.NativeRunspace.SessionStateProxy.InvokeCommand;
        commands.PreCommandLookupAction = CountLookup;
        commands.PostCommandLookupAction = CountLookup;
        commands.CommandNotFoundAction = CountLookup;
        foreach (var invocation in new[] { Name, module.QualifiedName, Alias, module.ModuleName + "\\" + Alias })
        {
            var draft = "# Off-engine editor lookup\n1 | " + invocation + " -ErrorAction Stop";
            var caret = draft.IndexOf(invocation, StringComparison.Ordinal) + 3;
            var location = Assert.IsType<LoadedDefinitionLocation>(await selected.GetLoadedDefinitionAsync(draft, caret, Token));
            Assert.Equal(module.Path, location.Target.SourcePath);
            Assert.Equal(module.Source, location.Target.Text);
            Assert.Equal(Name, location.Name);
            Assert.Equal(module.Source.IndexOf(Name, StringComparison.Ordinal), location.NameOffset);
            Assert.True(await location.DiskWitness.IsCurrentAsync(Token));
            Assert.Null(await peer.GetLoadedDefinitionAsync(draft, caret, Token));
        }

        var previousPath = Environment.GetEnvironmentVariable("PSModulePath");
        try
        {
            Environment.SetEnvironmentVariable("PSModulePath", module.Root + System.IO.Path.PathSeparator + previousPath);
            Assert.Equal(0, await CountLoadsAsync(peer, module.ModuleName));
            Assert.Null(await peer.GetLoadedDefinitionAsync(module.QualifiedName, 2, Token));
            Assert.Equal(0, await CountLoadsAsync(peer, module.ModuleName));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSModulePath", previousPath);
        }
        var shadowed = $"if ($true) {{ function {Name} {{}} }}\n{Alias}";
        Assert.Null(await selected.GetLoadedDefinitionAsync(shadowed, shadowed.Length, Token));
        Assert.False(File.Exists(module.Marker));
        Assert.Equal(0, lookups);

        void CountLookup(object? sender, CommandLookupEventArgs args)
        {
            if (args.CommandName.Contains(Name, StringComparison.OrdinalIgnoreCase) || args.CommandName == Alias)
            {
                Interlocked.Increment(ref lookups);
            }
        }
    }

    [Theory]
    [InlineData("function " + Name + " {}\n" + Alias, Alias)]
    [InlineData("if ($true) { function " + Name + " {} }\n" + Name, Name)]
    [InlineData("Set-Alias " + Name + " Get-Item\n" + Name, Name)]
    [InlineData(". $helper\n" + Name, Name)]
    [InlineData("# " + Name, Name)]
    [InlineData("\"$(" + Name + ")\"", Name)]
    [InlineData("Write-Output " + Name, Name)]
    public void LoadedFallbackDoesNotGuessAtAReboundOrNonCommandName(string draft, string name)
    {
        var caret = draft.LastIndexOf(name, StringComparison.Ordinal) + 2;
        var call = LoadedCommandDefinition.FindCall(draft, caret, Token);
        if (name == Alias || draft.StartsWith("if", StringComparison.Ordinal))
        {
            Assert.NotNull(call);
            Assert.True(call.MayBeShadowed(Name));
        }
        else
        {
            Assert.Null(call);
        }
    }

    [Fact]
    public async Task RetiresTheSourceWitnessAfterEvenAnUnrelatedDiskChange()
    {
        using var module = new ModuleFile();
        await using var session = new PowerShellSession("loaded-definition-source-changed");
        await ExecuteAsync(session, $"Import-Module '{Escape(module.Path)}'");
        var original = Assert.IsType<LoadedDefinitionLocation>(await session.GetLoadedDefinitionAsync(module.QualifiedName, 2, Token));
        await File.AppendAllTextAsync(module.Path, "# Module source changed since import\r\n", Token);
        Assert.False(await original.DiskWitness.IsCurrentAsync(Token));
        Assert.Null(await session.GetLoadedDefinitionAsync(module.QualifiedName, 2, Token));
        Assert.False(File.Exists(module.Marker));
    }

    [Fact]
    public async Task QualifiedCallCanReachTheLoadedModuleButBareAndAliasCallsRespectTheLiveWinner()
    {
        using var module = new ModuleFile();
        await using var session = new PowerShellSession("loaded-definition-shadow");
        await ExecuteAsync(session, $"Import-Module '{Escape(module.Path)}'; function global:{Name} {{ 'in-memory winner' }}");
        Assert.Null(await session.GetLoadedDefinitionAsync(Name, 2, Token));
        Assert.Null(await session.GetLoadedDefinitionAsync(Alias, 2, Token));
        var result = Assert.IsType<LoadedDefinitionLocation>(await session.GetLoadedDefinitionAsync(module.QualifiedName, 2, Token));
        Assert.Equal(module.Path, result.Target.SourcePath);
        Assert.False(File.Exists(module.Marker));
    }

    [Fact]
    public async Task ReadsTheLoadedDotSourcedFilterAndRefusesToFollowAReplacementLink()
    {
        using var module = new ModuleFile();
        var helper = System.IO.Path.Combine(module.Root, "LoadedHelper.ps1");
        var source = "# Measured values\r\nfilter " + Name + " { throw 'Do not run' }\r\n";
        await File.WriteAllTextAsync(helper, source, Token);
        await using var session = new PowerShellSession("loaded-definition-dot-source");
        await ExecuteAsync(session, $". '{Escape(helper)}'");
        var result = Assert.IsType<LoadedDefinitionLocation>(await session.GetLoadedDefinitionAsync(Name, 2, Token));
        Assert.Equal(helper, result.Target.SourcePath);
        Assert.Equal(source.IndexOf(Name, StringComparison.Ordinal), result.NameOffset);
        if (!OperatingSystem.IsWindows())
        {
            var other = System.IO.Path.Combine(module.Root, "MovedHelper.ps1");
            File.Move(helper, other);
            File.CreateSymbolicLink(helper, other);
            Assert.False(await result.DiskWitness.IsCurrentAsync(Token));
            Assert.Null(await session.GetLoadedDefinitionAsync(Name, 2, Token));
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpensTheExactLoadedModuleNavigatesBackAndKeepsDirtyTabsUntouched(bool fromContextMenu)
    {
        using var module = new ModuleFile();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var caller = owner.SelectedDocument!;
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        await ExecuteAsync(runspace.Session, $"Import-Module '{Escape(module.Path)}'");
        caller.Text = "#region @1 Station inventory\r\n" + module.QualifiedName + " -Station 'North'\r\n#endregion\r\n";
        var nameOffset = module.Source.IndexOf(Name, StringComparison.Ordinal);
        var callOffset = caller.Text.IndexOf(Name, StringComparison.Ordinal) + 2;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == caller.Text && editor.Bounds.Width > 0);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = callOffset;
        if (fromContextMenu)
        {
            var view = editor.TextArea.TextView;
            view.EnsureVisualLines();
            var position = view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(callOffset)), VisualYPosition.TextMiddle);
            var point = view.TranslatePoint(position - view.ScrollOffset + new Vector(1, 0), shell.Window)!.Value;
            shell.Window.MouseDown(point, MouseButton.Right);
            shell.Window.MouseUp(point, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Go to Definition") && item.Bounds.Width > 0));
            var action = Assert.Single(view.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Go to Definition"));
            var popup = TopLevel.GetTopLevel(action)!;
            var click = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(click, MouseButton.Left);
            popup.MouseUp(click, MouseButton.Left);
        }
        else
        {
            Press(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12);
        }
        await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == module.Path &&
            EditorShows(module.Source, nameOffset));
        var target = owner.SelectedDocument!;
        Assert.False(target.IsDirty);
        Assert.StartsWith("Loaded definition:", owner.StatusText);
        if (!fromContextMenu)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-loaded-module-definition.png", shell.ContentRoot)));
        }

        Press(Key.OemMinus, RawInputModifiers.Control, PhysicalKey.Minus);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, caller) && EditorShows(caller.Text, callOffset));
        Press(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, target) && EditorShows(module.Source, nameOffset));
        Assert.Equal(2, owner.Documents.Count);

        var dirty = "# In progress\n" + module.Source;
        target.Text = dirty;
        Press(Key.OemMinus, RawInputModifiers.Control, PhysicalKey.Minus);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, caller) && EditorShows(caller.Text, callOffset));
        Press(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12);
        await UiTestHost.WaitForAsync(() => owner.StatusText.StartsWith("The open document differs", StringComparison.Ordinal));
        Assert.Same(caller, owner.SelectedDocument);
        Assert.Equal(dirty, target.Text);
        Assert.Equal(module.Source, await File.ReadAllTextAsync(module.Path, Token));
        Assert.False(File.Exists(module.Marker));
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);

        bool EditorShows(string text, int offset) => UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor") is var current &&
            current.Text == text && current.CaretOffset == offset && current.TextArea.IsFocused;

        void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical)
        {
            shell.Window.KeyPress(key, modifiers, physical, null);
            shell.Window.KeyRelease(key, modifiers, physical, null);
        }
    }

    private static async Task ExecuteAsync(IPowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }

    private static async Task<int> CountLoadsAsync(IPowerShellSession session, string name)
    {
        int? count = null;
        var events = await session.ExecuteAsync(new ExecutionRequest($"@(Get-Module -Name '{name}').Count"), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            if (item is OutputReceivedEvent output)
            {
                count = Convert.ToInt32(PSObject.AsPSObject(output.Value).BaseObject);
            }
        }
        return count ?? throw new InvalidOperationException("No module count returned.");
    }

    private static string Escape(string path) => path.Replace("'", "''");

    private sealed class ModuleFile : IDisposable
    {
        public string Root { get; } = Directory.CreateDirectory(System.IO.Path.Combine(TestPaths.FindRepoRoot(),
            "Agentworking", $"loaded-definition-{Guid.NewGuid():N}")).FullName;
        public string ModuleName => "PsaInventory";
        public string QualifiedName => ModuleName + "\\" + Name;
        public string Marker => System.IO.Path.Combine(Root, "run-marker");
        public string Path { get; }
        public string Source => $"# Station inventory helpers\r\n\r\n#region @1 Reading\r\nfunction {Name} {{\r\n" +
            "    param([string]$Station)\r\n    [IO.File]::WriteAllText((Join-Path $PSScriptRoot '../run-marker'), $Station)\r\n" +
            $"    [pscustomobject]@{{ Station = $Station; Reading = 24 }}\r\n}}\r\n#endregion\r\n\r\n" +
            $"Set-Alias -Name {Alias} -Value {Name}\r\nExport-ModuleMember -Function {Name} -Alias {Alias}\r\n";

        public ModuleFile()
        {
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(Root, ModuleName)).FullName;
            Path = System.IO.Path.Combine(folder, ModuleName + ".psm1");
            File.WriteAllText(Path, Source);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
