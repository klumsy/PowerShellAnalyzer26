using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace PowerShellAnalyzer.App.Views;

public interface IWorkspacePathPicker
{
    Task<string?> PickFolderAsync(Window owner);
    Task<string?> PickMoveFolderAsync(Window owner, string workspaceRoot) => PickFolderAsync(owner);
    Task<string?> PickFileAsync(Window owner);
    Task<string?> PickSavePathAsync(Window owner, string suggestedName);
    Task<string?> PickResultsExportPathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    Task<string?> PickInspectorSheetPathAsync(Window owner) => Task.FromResult<string?>(null);
    Task<string?> PickResultsHtmlPathAsync(Window owner) => Task.FromResult<string?>(null);
    Task<string?> PickResultsSnapshotPathAsync(Window owner, string? suggestedName) => Task.FromResult<string?>(null);
    Task<string?> PickResultsLayoutPathAsync(Window owner, bool save) => Task.FromResult<string?>(null);
    Task<string?> PickDebuggerWatchSetPathAsync(Window owner, bool export) => Task.FromResult<string?>(null);
    Task<string?> PickBreakpointSetPathAsync(Window owner, bool export) => Task.FromResult<string?>(null);
    Task<string?> PickSourceExportPathAsync(Window owner, string suggestedName, bool rtf) => Task.FromResult<string?>(null);
    Task<string?> PickChartImageSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    Task<string?> PickConsoleTranscriptPathAsync(Window owner) => Task.FromResult<string?>(null);
    Task<string?> PickSnippetExchangePathAsync(Window owner, bool export) => Task.FromResult<string?>(null);
}

internal sealed class WorkspacePathPicker : IWorkspacePathPicker
{
    public Task<string?> PickInspectorSheetPathAsync(Window owner) =>
        PickCsvPathAsync(owner, "Export Captured Properties as CSV", "properties.csv");

    public async Task<string?> PickResultsHtmlPathAsync(Window owner)
    {
        using var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Results Report", SuggestedFileName = "results-report.html", DefaultExtension = "html", ShowOverwritePrompt = false,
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

    public async Task<string?> PickFolderAsync(Window owner)
    {
        var items = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Folder",
            AllowMultiple = false
        });
        return GetLocalPath(items.FirstOrDefault());
    }

    public async Task<string?> PickFileAsync(Window owner)
    {
        var items = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            AllowMultiple = false
        });
        return GetLocalPath(items.FirstOrDefault());
    }

    public async Task<string?> PickSavePathAsync(Window owner, string suggestedName)
    {
        var item = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Script As",
            SuggestedFileName = suggestedName
        });
        return GetLocalPath(item);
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
