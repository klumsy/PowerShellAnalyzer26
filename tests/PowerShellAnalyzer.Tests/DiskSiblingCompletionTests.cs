using System.Runtime.InteropServices;
using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DiskSiblingCompletionTests
{
    internal const string Import = ". \"$PSScriptRoot/Helpers.ps1\"\n";
    internal const string DiskName = "Get-WorkspaceDisk";
    internal const string Declaration = "function " + DiskName + " { param([string]$Destination, [string]$Detail) }";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Get-WorkspaceD^Typo # keep", "Get-WorkspaceDTypo", DiskName, CompletionKind.Command, false)]
    [InlineData(DiskName + " -Des^Typo value # keep", "-DesTypo", "-Destination", CompletionKind.ParameterName, true)]
    public async Task UnopenedSiblingSuppliesNameAndSafeParametersAtNativeCompatibleSpans(
        string query, string token, string expected, CompletionKind kind, bool bom)
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, Declaration, new UTF8Encoding(bom), Token);
        await using var session = new PowerShellSession("disk-sibling-completion");
        var request = Request(files, query);
        var baseline = await BaselineAsync(session, request);
        var items = await session.CompleteEditorAsync(request, Token);
        Assert.Equal(baseline, items.Take(baseline.Count));
        var addition = Assert.Single(items.Skip(baseline.Count));
        Assert.Equal(expected, addition.CompletionText);
        Assert.Equal(kind, addition.Kind);
        Assert.Equal(request.Caller.Text.IndexOf(token, StringComparison.Ordinal), addition.ReplacementIndex);
        Assert.Equal(token.Length, addition.ReplacementLength);
        Assert.Contains("Helpers.ps1", addition.ToolTip);
        Assert.Equal(baseline, await session.CompleteAsync(request.Caller.Text, request.CaretOffset, Token));

        var definition = Request(files, DiskName + "^");
        var location = Assert.IsType<DotSourcedDefinitionLocation>(await session.GetDotSourcedDefinitionAsync(
            new(definition.WorkspaceRoot, definition.Caller, definition.CaretOffset, []), Token));
        Assert.Equal(files.Helper, location.Target.SourcePath);
        Assert.Equal(Declaration.IndexOf(DiskName, StringComparison.Ordinal), location.NameOffset);
        Assert.True(await Assert.IsAssignableFrom<IDefinitionDiskWitness>(location.DiskWitness).IsCurrentAsync(Token));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Fact]
    public async Task NativeRowsRemainFirstAndDirtySiblingWinsEvenWhenItHasNoMatchingDeclarations()
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, Declaration, Token);
        await using var session = new PowerShellSession("disk-sibling-precedence");
        var events = await session.ExecuteAsync(new ExecutionRequest("function Get-WorkspaceDemo {}"), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
        var request = Request(files, "Get-WorkspaceD^");
        var baseline = await BaselineAsync(session, request);
        Assert.Contains(baseline, item => item.CompletionText == "Get-WorkspaceDemo");
        var disk = await session.CompleteEditorAsync(request, Token);
        Assert.Equal(baseline, disk.Take(baseline.Count));
        Assert.Equal(DiskName, Assert.Single(disk.Skip(baseline.Count)).CompletionText);

        var dirty = new WorkspaceScriptSnapshot(files.Helper, "function Get-WorkspaceDirty {}", 9);
        var fromBuffer = await session.CompleteEditorAsync(request with { OpenScripts = [dirty] }, Token);
        Assert.Equal(baseline, fromBuffer.Take(baseline.Count));
        Assert.Equal("Get-WorkspaceDirty", Assert.Single(fromBuffer.Skip(baseline.Count)).CompletionText);
        foreach (var text in new[] { "", "function Broken {" })
        {
            Assert.Equal(baseline, await session.CompleteEditorAsync(request with { OpenScripts = [dirty with { Text = text }] }, Token));
        }
    }

    [Fact]
    public void BoundedReaderRejectsInvalidUtf8NulAndOversize()
    {
        using var files = new DotSourcedDefinitionFiles();
        const string query = "Get-WorkspaceD^";
        var request = Request(files, query);
        var atLimit = Declaration + "\n#" + new string('a', DiskSiblingSource.MaximumBytes - Declaration.Length - 2);
        File.WriteAllText(files.Helper, atLimit, new UTF8Encoding(false));
        Assert.Equal(DiskName, Assert.Single(Append(request)).CompletionText);
        File.AppendAllText(files.Helper, "x");
        Assert.Empty(Append(request));
        File.WriteAllBytes(files.Helper, [.. Encoding.UTF8.GetBytes(Declaration + "\n# "), 0xc3, 0x28]);
        Assert.Empty(Append(request));
        File.WriteAllText(files.Helper, Declaration + "\n# \0");
        Assert.Empty(Append(request));
    }

    [Fact]
    public void DirectoryMissingAndFifoAreOrdinaryMisses()
    {
        using var files = new DotSourcedDefinitionFiles();
        var request = Request(files, "Get-WorkspaceD^");
        File.Delete(files.Helper);
        Assert.Empty(Append(request));
        Directory.CreateDirectory(files.Helper);
        Assert.Empty(Append(request));
        Directory.Delete(files.Helper);
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
        {
            Assert.Equal(0, OperatingSystem.IsMacOS() ? MacFifo(files.Helper, 384) : LinuxFifo(files.Helper, 384));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            Assert.Empty(DotSourcedCompletion.Append(request, [], _ => false, timeout.Token));
        }
    }

    [Fact]
    public void LeafAndAncestorLinksNeverProvideDiskText()
    {
        using var files = new DotSourcedDefinitionFiles();
        var outside = Directory.CreateDirectory(Path.Combine(files.Root, "other")).FullName;
        var external = Path.Combine(outside, "Helpers.ps1");
        File.WriteAllText(external, Declaration);
        var externalCaller = Path.Combine(outside, "Main.ps1");
        File.WriteAllText(externalCaller, "");
        File.Delete(files.Helper);
        TryCreateLink(() => File.CreateSymbolicLink(files.Helper, external));
        var request = Request(files, "Get-WorkspaceD^");
        Assert.Null(DiskSiblingSource.Read(files.Helper, Token));
        Assert.Empty(Append(request));

        var link = Path.Combine(files.Workspace, "link");
        TryCreateLink(() => Directory.CreateSymbolicLink(link, outside));
        Assert.Null(DiskSiblingSource.Read(Path.Combine(link, "Helpers.ps1"), Token));
        Assert.Empty(Append(request with { Caller = request.Caller with { SourcePath = Path.Combine(link, "Main.ps1") } }));
    }

    [Fact]
    public void UnsafeDiskSourceIsNeitherLoadedNorFollowedEvenThroughALiteralImport()
    {
        using var files = new DotSourcedDefinitionFiles();
        var module = Path.Combine(files.Root, "DiskDiscovery.psm1");
        File.WriteAllText(module, $"[IO.File]::WriteAllText('{files.ExecutedMarker.Replace("'", "''")}', 'loaded')");
        File.WriteAllText(files.Helper, $"using <# separator #> module '{module.Replace("'", "''")}'\n" + Declaration);
        var request = Request(files, "Get-WorkspaceD^");
        Assert.Empty(Append(request));
        Assert.False(File.Exists(files.ExecutedMarker));

        File.WriteAllText(Path.Combine(files.Workspace, "Other.ps1"), Declaration);
        File.WriteAllText(files.Helper, "if ($true) { . \"$PSScriptRoot/Other.ps1\" }\n");
        Assert.Empty(Append(request));
        File.WriteAllText(files.Helper, ". \"$PSScriptRoot/Other.ps1\"\n");
        File.WriteAllText(Path.Combine(files.Workspace, "Other.ps1"), $"using module '{module.Replace("'", "''")}'\n" + Declaration);
        Assert.Empty(Append(request));
        Assert.False(File.Exists(files.ExecutedMarker));
        File.WriteAllText(files.Helper, Declaration);
        Assert.Empty(Append(Request(files, "if ($true) {\n" + Import + "}\nGet-WorkspaceD^", includeImport: false)));
        Assert.Empty(Append(Request(files, ". \"$(Get-Location)/Helpers.ps1\"\nGet-WorkspaceD^", includeImport: false)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FileChangeAfterParsingDiscardsTheWholeDiskAugmentation(bool replace)
    {
        using var files = new DotSourcedDefinitionFiles();
        File.WriteAllText(files.Helper, Declaration);
        var originalTime = File.GetLastWriteTimeUtc(files.Helper);
        var nextText = Declaration.Replace(DiskName, "Get-WorkspaceNext", StringComparison.Ordinal);
        var request = Request(files, "Get-Workspace^");
        var checkedName = false;
        var result = DotSourcedCompletion.Append(request, [], name =>
        {
            Assert.Equal(DiskName, name);
            checkedName = true;
            var path = replace ? files.Helper + ".new" : files.Helper;
            File.WriteAllText(path, nextText);
            File.SetLastWriteTimeUtc(path, originalTime);
            if (replace)
            {
                File.Move(path, files.Helper, overwrite: true);
            }
            return false;
        }, Token);

        Assert.True(checkedName);
        Assert.Empty(result);
        Assert.Equal("Get-WorkspaceNext", Assert.Single(Append(request)).CompletionText);
    }

    private static WorkspaceCompletionRequest Request(DotSourcedDefinitionFiles files, string query, bool includeImport = true)
    {
        var source = (includeImport ? Import : "") + query;
        var caret = source.IndexOf('^');
        return new(files.Workspace, new(files.Main, source.Remove(caret, 1), 3), caret, []);
    }

    private static CompletionItem[] Append(WorkspaceCompletionRequest request) =>
        DotSourcedCompletion.Append(request, [], _ => false, Token);

    private static Task<IReadOnlyList<CompletionItem>> BaselineAsync(PowerShellSession session, WorkspaceCompletionRequest request) =>
        session.CompleteEditorAsync(request.Caller.Text, request.CaretOffset, Token);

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

    [DllImport("libSystem.B.dylib", EntryPoint = "mkfifo")]
    private static extern int MacFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int LinuxFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
