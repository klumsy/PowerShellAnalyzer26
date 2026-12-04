using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class ExplorerFileComparisonViewModel : DocumentComparisonViewModel
{
    internal sealed record Input(string RelativePath, bool IsDraft, Func<CancellationToken, Task<WorkspaceDocumentText?>> Read,
        Func<bool> IsCurrent, string? Label = null);

    private readonly Input _baseline;
    private readonly Input _current;
    private readonly Func<bool> _isCurrent;
    private readonly string? _gitCommit;

    internal ExplorerFileComparisonViewModel(Input baseline, Input current, Func<bool> isCurrent, string? gitCommit = null)
    {
        _baseline = baseline;
        _current = current;
        _isCurrent = isCurrent;
        _gitCommit = gitCommit;
        BaselinePath = baseline.RelativePath;
        FilePath = current.RelativePath;
        BaselineLabel = gitCommit is not null ? $"HEAD at {gitCommit}" : Label("Baseline", baseline.IsDraft);
        CurrentLabel = current.Label ?? Label("Current", current.IsDraft);
    }

    public override string WindowTitle => _gitCommit is null ? "Compare Explorer Files" : "Compare with Git HEAD";
    public override string LeftColumn => _gitCommit is null ? "Base" : "HEAD";
    public override string RightColumn => "Current";
    public override string RowsLabel => "Baseline to current text changes";
    public override bool IsExplorerComparison => true;

    internal override async Task LoadAsync()
    {
        var token = Token;
        try
        {
            if (!CheckCurrent()) return;
            var files = await Task.WhenAll(_baseline.Read(token), _current.Read(token));
            if (!CheckCurrent()) return;
            if (files[0] is not { } baseline || files[1] is not { } current)
            {
                var file = files[0] is null ? _baseline.RelativePath : _current.RelativePath;
                Summary = files[0] is null && _gitCommit is not null
                    ? $"No supported text baseline for {file} at HEAD {_gitCommit}."
                    : $"Could not read {file} as a small, ordinary text file in this workspace.";
                return;
            }

            var result = await Task.Run(() => DocumentTextComparison.Compare(baseline.Text, current.Text, token), token);
            if (!CheckCurrent()) return;
            if (result is null)
            {
                Summary = "The files or the changed region are too large for this comparison.";
                return;
            }

            Rows = result.Lines;
            Summary = Rows.Count == 0 ? "No text differences." : $"+{result.Added} current  /  -{result.Removed} baseline" +
                (result.HasClippedRows ? "  |  Preview limited to the first 2,000 rows" : "");
            if (current.HasEncodingChangeFrom(baseline))
                Summary += $"  |  Encoding: {WorkspaceDocumentText.EncodingLabel(baseline.Encoding)} to {WorkspaceDocumentText.EncodingLabel(current.Encoding)}.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or ObjectDisposedException)
        {
            if (CheckCurrent()) Summary = "Could not read comparison files: " + error.Message;
        }

        bool CheckCurrent()
        {
            if (token.IsCancellationRequested) return false;
            if (_isCurrent() && _baseline.IsCurrent() && _current.IsCurrent()) return true;
            Summary = "The selection or one of its drafts changed. Compare the files again.";
            return false;
        }
    }

    private static string Label(string side, bool draft) => $"{side} ({(draft ? "unsaved draft" : "disk")})";
}
