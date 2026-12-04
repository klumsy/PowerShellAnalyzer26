using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace PowerShellAnalyzer.App.Views;

public interface IWorkspacePathPicker
{
    Task<string?> PickFolderAsync(Window owner);
    Task<string?> PickFolderAsync(Window owner, IReadOnlyList<string> startFolders) => PickFolderAsync(owner);
    Task<string?> PickMoveFolderAsync(Window owner, string workspaceRoot) => PickFolderAsync(owner);
    Task<string?> PickFileAsync(Window owner);
    Task<string?> PickFileAsync(Window owner, IReadOnlyList<string> startFolders) => PickFileAsync(owner);
    Task<string?> PickSavePathAsync(Window owner, string suggestedName);
    Task<string?> PickSavePathAsync(Window owner, string suggestedName, IReadOnlyList<string> startFolders) =>
        PickSavePathAsync(owner, suggestedName);
    Task<string?> PickResultsExportPathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    Task<string?> PickInspectorSheetPathAsync(Window owner) => Task.FromResult<string?>(null);
    Task<string?> PickHtmlExportPathAsync(Window owner, bool resultsReport) => Task.FromResult<string?>(null);
    Task<string?> PickResultsSnapshotPathAsync(Window owner, string? suggestedName) => Task.FromResult<string?>(null);
    Task<string?> PickResultsLayoutPathAsync(Window owner, bool save) => Task.FromResult<string?>(null);
    Task<string?> PickDebuggerWatchSetPathAsync(Window owner, bool export) => Task.FromResult<string?>(null);
    Task<string?> PickBreakpointSetPathAsync(Window owner, bool export) => Task.FromResult<string?>(null);
    Task<string?> PickSourceExportPathAsync(Window owner, string suggestedName, bool rtf) => Task.FromResult<string?>(null);
    Task<string?> PickChartImageSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    Task<string?> PickConsoleTranscriptPathAsync(Window owner) => Task.FromResult<string?>(null);
    Task<string?> PickXmlExportPathAsync(Window owner, bool element) => Task.FromResult<string?>(null);
    Task<string?> PickSnippetExchangePathAsync(Window owner, bool export) => Task.FromResult<string?>(null);
}

internal sealed class WorkspacePathPicker : IWorkspacePathPicker
{
    public Task<string?> PickInspectorSheetPathAsync(Window owner) =>
        PickCsvPathAsync(owner, "Export Captured Properties as CSV", "properties.csv");

    public async Task<string?> PickHtmlExportPathAsync(Window owner, bool resultsReport)
    {
        using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = resultsReport ? "Save Results Report" : "Save Pipeline HTML",
            SuggestedFileName = resultsReport ? "results-report.html" : "pipeline-output.html",
            DefaultExtension = "html", ShowOverwritePrompt = false,
            FileTypeChoices = [new("HTML document") { Patterns = ["*.html"], MimeTypes = ["text/html"] }]
        });
        return GetLocalPath(item);
    }

    public async Task<string?> PickResultsLayoutPathAsync(Window owner, bool save)
    {
        var layout = new FilePickerFileType("PowerShell Analyzer results layout") { Patterns = ["*.psa-layout.json"] };
        if (save)
        {
            using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Results Layout", SuggestedFileName = "results.psa-layout.json",
                DefaultExtension = "json", FileTypeChoices = [layout], ShowOverwritePrompt = false
            });
            return GetLocalPath(file);
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Apply Results Layout", AllowMultiple = false, FileTypeFilter = [layout]
        });
        using var selected = files.FirstOrDefault();
        return GetLocalPath(selected);
    }

    public async Task<string?> PickSnippetExchangePathAsync(Window owner, bool export)
    {
        var portable = new FilePickerFileType("VS Code snippets") { Patterns = ["*.code-snippets"] };
        if (export)
        {
            using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Personal PowerShell Snippets", SuggestedFileName = "powershell.code-snippets",
                DefaultExtension = "code-snippets", FileTypeChoices = [portable], ShowOverwritePrompt = false
            });
            return GetLocalPath(item);
        }
        var items = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import PowerShell Snippets", AllowMultiple = false,
            FileTypeFilter = [portable, new("Snippet JSON or JSONC") { Patterns = ["*.json", "*.jsonc"] }]
        });
        using var selected = items.FirstOrDefault();
        return GetLocalPath(selected);
    }

    public async Task<string?> PickConsoleTranscriptPathAsync(Window owner)
    {
        using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Console Transcript", SuggestedFileName = "console-transcript.txt",
            DefaultExtension = "txt", ShowOverwritePrompt = false,
            FileTypeChoices = [new("Text transcript") { Patterns = ["*.txt"], MimeTypes = ["text/plain"] }]
        });
        return GetLocalPath(item);
    }

    public async Task<string?> PickXmlExportPathAsync(Window owner, bool element)
    {
        using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = element ? "Save XML Element" : "Save Captured XML",
            SuggestedFileName = element ? "xml-element.xml" : "xml-output.xml",
            DefaultExtension = "xml", ShowOverwritePrompt = false,
            FileTypeChoices = [new("XML document") { Patterns = ["*.xml"], MimeTypes = ["application/xml"] }]
        });
        return GetLocalPath(item);
    }

    public async Task<string?> PickChartImageSavePathAsync(Window owner, string suggestedName)
    {
        using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Chart Image", SuggestedFileName = suggestedName,
            DefaultExtension = "png", ShowOverwritePrompt = false,
            FileTypeChoices = [new("PNG image") { Patterns = ["*.png"], MimeTypes = ["image/png"] }]
        });
        return GetLocalPath(item);
    }

    public async Task<string?> PickSourceExportPathAsync(Window owner, string suggestedName, bool rtf)
    {
        using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = rtf ? "Export PowerShell Source as RTF" : "Export PowerShell Source as HTML",
            SuggestedFileName = suggestedName, DefaultExtension = rtf ? "rtf" : "html", ShowOverwritePrompt = false,
            FileTypeChoices = rtf
                ? [new("Rich text") { Patterns = ["*.rtf"], MimeTypes = ["text/rtf"] }]
                : [new("HTML document") { Patterns = ["*.html"], MimeTypes = ["text/html"] }]
        });
        return GetLocalPath(item);
    }

    public async Task<string?> PickBreakpointSetPathAsync(Window owner, bool export)
    {
        var json = new FilePickerFileType("Breakpoint set") { Patterns = ["*.json"], MimeTypes = ["application/json"] };
        if (export)
        {
            using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Breakpoint Set", SuggestedFileName = "breakpoints.psa-set.json", DefaultExtension = "json",
                FileTypeChoices = [json], ShowOverwritePrompt = false
            });
            return GetLocalPath(item);
        }
        var items = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Breakpoint Set", AllowMultiple = false, FileTypeFilter = [json]
        });
        using var selected = items.FirstOrDefault();
        return GetLocalPath(selected);
    }

    public async Task<string?> PickResultsSnapshotPathAsync(Window owner, string? suggestedName)
    {
        var snapshot = new FilePickerFileType("PowerShell Analyzer results snapshot") { Patterns = ["*.psa-results.json"] };
        if (suggestedName is not null)
        {
            using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Results Snapshot", SuggestedFileName = suggestedName,
                DefaultExtension = "json", FileTypeChoices = [snapshot], ShowOverwritePrompt = false
            });
            return GetLocalPath(item);
        }
        var items = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Results Snapshot", AllowMultiple = false, FileTypeFilter = [snapshot]
        });
        using var selected = items.FirstOrDefault();
        return GetLocalPath(selected);
    }

    public async Task<string?> PickDebuggerWatchSetPathAsync(Window owner, bool export)
    {
        var json = new FilePickerFileType("Debugger watch set") { Patterns = ["*.json"], MimeTypes = ["application/json"] };
        if (export)
        {
            using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Debugger Watch Set", SuggestedFileName = "debugger-watch-set.json",
                DefaultExtension = "json", FileTypeChoices = [json], ShowOverwritePrompt = false
            });
            return GetLocalPath(item);
        }
        var items = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Debugger Watch Set", AllowMultiple = false, FileTypeFilter = [json]
        });
        using var selected = items.FirstOrDefault();
        return GetLocalPath(selected);
    }

    public async Task<string?> PickMoveFolderAsync(Window owner, string workspaceRoot)
    {
        using var root = await owner.StorageProvider.TryGetFolderFromPathAsync(workspaceRoot);
        var items = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Move to Folder in Workspace",
            SuggestedStartLocation = root,
            AllowMultiple = false
        });
        return GetLocalPath(items.FirstOrDefault());
    }

    public Task<string?> PickFolderAsync(Window owner) => PickFolderAsync(owner, startFolders: null);

    public async Task<string?> PickFolderAsync(Window owner, IReadOnlyList<string>? startFolders)
    {
        var provider = owner.StorageProvider;
        using var start = startFolders is null ? null : await ResolveStartFolderAsync(provider, startFolders);
        if (!owner.IsVisible) return null;
        var items = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Folder",
            SuggestedStartLocation = start,
            AllowMultiple = false
        });
        using var folder = items.FirstOrDefault();
        return GetLocalPath(folder);
    }

    public Task<string?> PickFileAsync(Window owner) => PickFileAsync(owner, []);

    public async Task<string?> PickFileAsync(Window owner, IReadOnlyList<string> startFolders)
    {
        var provider = owner.StorageProvider;
        using var start = await ResolveStartFolderAsync(provider, startFolders);
        if (!owner.IsVisible) return null;
        var items = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            SuggestedStartLocation = start,
            AllowMultiple = false
        });
        using var file = items.FirstOrDefault();
        return GetLocalPath(file);
    }

    public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => PickSavePathAsync(owner, suggestedName, []);

    public async Task<string?> PickSavePathAsync(Window owner, string suggestedName, IReadOnlyList<string> startFolders)
    {
        var provider = owner.StorageProvider;
        using var start = await ResolveStartFolderAsync(provider, startFolders);
        if (!owner.IsVisible) return null;
        using var item = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Script As",
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = start
        });
        return GetLocalPath(item);
    }

    private static async Task<IStorageFolder?> ResolveStartFolderAsync(IStorageProvider provider, IReadOnlyList<string> startFolders)
    {
        if (await FindAccessibleFolderAsync(startFolders) is { } explicitFolder) return explicitFolder;

        var fallbackFolders = await Task.Run(() => new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify)
        });
        return await FindAccessibleFolderAsync(fallbackFolders.Distinct());

        async Task<IStorageFolder?> FindAccessibleFolderAsync(IEnumerable<string> candidates)
        {
            foreach (var path in candidates)
            {
                if (!Path.IsPathFullyQualified(path) || !await Task.Run(() => Directory.Exists(path))) continue;
                try
                {
                    if (await provider.TryGetFolderFromPathAsync(path) is { } folder) return folder;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    // A missing or inadmissible hint must not prevent opening the picker.
                }
            }
            return null;
        }
    }

    public Task<string?> PickResultsExportPathAsync(Window owner, string suggestedName) =>
        PickCsvPathAsync(owner, "Export Grouped Results as CSV", suggestedName);

    private static async Task<string?> PickCsvPathAsync(Window owner, string title, string suggestedName)
    {
        var csv = new FilePickerFileType("CSV data") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] };
        using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "csv",
            FileTypeChoices = [csv],
            ShowOverwritePrompt = false
        });
        return GetLocalPath(item);
    }

    private static string? GetLocalPath(IStorageItem? item) => item is null
        ? null
        : item.TryGetLocalPath() ?? throw new NotSupportedException("Choose a path on the local file system.");
}
