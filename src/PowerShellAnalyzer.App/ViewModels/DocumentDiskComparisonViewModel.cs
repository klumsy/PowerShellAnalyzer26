using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DocumentDiskComparisonViewModel : ViewModelBase, IDisposable
{
    private readonly IWorkspaceFileService _files;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly string _editorText;
    private readonly string _lastSaved;
    private bool _canMerge;
    private string _summary = "Reading the disk snapshot...";
    private IReadOnlyList<DocumentTextComparison.Line> _rows = [];

    internal DocumentDiskComparisonViewModel(IWorkspaceFileService files, string path, string editorText, string lastSaved)
    {
        _files = files;
        FilePath = path;
        FileName = Path.GetFileName(path);
        _editorText = editorText;
        _lastSaved = lastSaved;
    }

    public string FilePath { get; }
    public string FileName { get; }
    public bool CanMerge { get => _canMerge; private set => SetProperty(ref _canMerge, value); }
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }
    public IReadOnlyList<DocumentTextComparison.Line> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    internal async Task LoadAsync()
    {
        const string tooLarge = "The file or the changed region is too large for this comparison.";
        var token = _cancellation.Token;
        try
        {
            if (_editorText.Length > DocumentTextComparison.CharacterLimit)
            {
                Summary = tooLarge;
                return;
            }
            var disk = await _files.ReadTextWithinLimitAsync(FilePath, DocumentTextComparison.CharacterLimit, token);
            token.ThrowIfCancellationRequested();
            CanMerge = disk is not null && disk != _lastSaved;
            var result = disk is null ? null : await Task.Run(() => DocumentTextComparison.Compare(disk, _editorText, token), token);
            token.ThrowIfCancellationRequested();
            if (result is null)
            {
                Summary = tooLarge;
                return;
            }

            Rows = result.Lines;
            Summary = Rows.Count == 0 ? "No text differences." : $"+{result.Added} editor  /  -{result.Removed} disk" +
                (result.HasClippedRows ? "  |  Preview limited to the first 2,000 rows" : "");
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

    public void Dispose()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }
}
