using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DocumentDiskComparisonViewModel : DocumentComparisonViewModel
{
    private readonly IWorkspaceFileService _files;
    private readonly string _editorText;
    private readonly WorkspaceDocumentText _lastSaved;

    internal DocumentDiskComparisonViewModel(IWorkspaceFileService files, string path, string editorText, WorkspaceDocumentText lastSaved)
    {
        _files = files;
        FilePath = path;
        FileName = Path.GetFileName(path);
        _editorText = editorText;
        _lastSaved = lastSaved;
        Summary = "Reading the disk snapshot...";
    }

    internal override async Task LoadAsync()
    {
        const string tooLarge = "The file or the changed region is too large for this comparison.";
        var token = Token;
        try
        {
            if (_editorText.Length > DocumentTextComparison.CharacterLimit)
            {
                Summary = tooLarge;
                return;
            }
            var disk = await _files.ReadDocumentTextWithinLimitAsync(FilePath, DocumentTextComparison.CharacterLimit, token);
            token.ThrowIfCancellationRequested();
            var encodingChanged = disk?.HasEncodingChangeFrom(_lastSaved) == true;
            CanMerge = disk is not null && (encodingChanged || disk.Text != _lastSaved.Text);
            var result = disk is null ? null : await Task.Run(() => DocumentTextComparison.Compare(disk.Text, _editorText, token), token);
            token.ThrowIfCancellationRequested();
            if (result is null)
            {
                Summary = tooLarge;
                return;
            }

            Rows = result.Lines;
            IsEncodingOnlyChange = encodingChanged && Rows.Count == 0;
            Summary = Rows.Count == 0 ? "No text differences." : $"+{result.Added} editor  /  -{result.Removed} disk" +
                (result.HasClippedRows ? "  |  Preview limited to the first 2,000 rows" : "");
            if (encodingChanged)
                Summary += $"  |  Disk: {WorkspaceDocumentText.EncodingLabel(disk!.Encoding)} (was {WorkspaceDocumentText.EncodingLabel(_lastSaved.Encoding)}).";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!token.IsCancellationRequested)
            {
                Summary = error is FileNotFoundException or DirectoryNotFoundException
                    ? "The file is missing on disk. Use Save As to keep the editor draft."
                    : "Could not read the file on disk: " + error.Message;
            }
        }
    }
}
