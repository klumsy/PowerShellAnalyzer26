using System.Collections.Specialized;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void TrackBookmarks(DocumentTabViewModel document)
    {
        document.BookmarkLines.CollectionChanged += (_, _) =>
        {
            if (!Documents.Contains(document)) return;
            NextBookmarkCommand.NotifyCanExecuteChanged();
            PreviousBookmarkCommand.NotifyCanExecuteChanged();
        };
        document.SourceTextEdited += (before, after, edits, _) =>
        {
            if (document.PendingLineBookmarkEdit is { } pending)
            {
                document.PendingLineBookmarkEdit = null;
                if (edits is [var edit] && pending.Edit.Matches(edit, pending.Undo))
                {
                    var linesAfter = pending.Edit.Apply(document.BookmarkLines, pending.Undo).ToHashSet();
                    document.ReplaceBookmarkLines(SourceBookmarkLines.Read(after).Where(line => linesAfter.Contains(line.Number))
                        .Select(line => line.Number).Take(Math.Min(linesAfter.Count, WorkspaceTabBookmarks.MaxLines)).ToArray());
                    return;
                }
            }
            if (!document.HasBookmarks) return;
            IReadOnlyCollection<int> lines = document.BookmarkLines.ToArray();
            foreach (var change in ComposeSourceEdits(before, after, edits))
                lines = SourceBookmarkLines.Remap(lines, change.Before, change.After, change.Edit);
            document.ReplaceBookmarkLines(lines);
        };
    }

    private void OnBookmarkDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        NextBookmarkCommand.NotifyCanExecuteChanged();
        PreviousBookmarkCommand.NotifyCanExecuteChanged();
    }

    private Task ToggleBookmarkAsync()
    {
        if (SelectedDocument is not { } document) return Task.CompletedTask;
        var line = Math.Max(document.CaretLine, 1);
        if (document.BookmarkLines.Remove(line))
            StatusText = $"Bookmark cleared at line {line}.";
        else if (document.BookmarkLines.Count >= WorkspaceTabBookmarks.MaxLines)
            StatusText = $"A tab can hold up to {WorkspaceTabBookmarks.MaxLines} bookmarks.";
        else if (SourceBookmarkLines.Read(document.Text).Any(item => item.Number == line))
        {
            var index = document.BookmarkLines.TakeWhile(mark => mark < line).Count();
            document.BookmarkLines.Insert(index, line);
            StatusText = $"Bookmark set at line {line}.";
        }
        return Task.CompletedTask;
    }

    private bool CanNavigateBookmarks() => !_isDisposing && Documents.Any(document => document.HasBookmarks);

    private Task MoveToBookmarkAsync(int direction)
    {
        var selected = SelectedDocument;
        var selectedIndex = selected is null ? -1 : Documents.IndexOf(selected);
        if (selected is not null &&
            (direction > 0 ? selected.BookmarkLines.FirstOrDefault(line => line > selected.CaretLine)
                : selected.BookmarkLines.LastOrDefault(line => line < selected.CaretLine)) is > 0 and var lineInTab)
        {
            NavigateToBookmark(selected, lineInTab);
            return Task.CompletedTask;
        }
        var count = Documents.Count;
        if (selectedIndex < 0 && direction < 0) selectedIndex = 0;
        for (var hop = 1; hop <= count; hop++)
        {
            var index = (selectedIndex + direction * hop + count) % count;
            var document = Documents[index];
            if (!document.HasBookmarks) continue;
            NavigateToBookmark(document, direction > 0 ? document.BookmarkLines[0] : document.BookmarkLines[^1]);
            break;
        }
        return Task.CompletedTask;
    }

    internal void NavigateToBookmark(DocumentTabViewModel document, int line)
    {
        if (!Documents.Contains(document) || !document.BookmarkLines.Contains(line) ||
            SourceBookmarkLines.Read(document.Text).FirstOrDefault(item => item.Number == line) is not { Number: > 0 } target)
            return;
        var origin = CaptureSourceNavigationPoint();
        document.CaretLine = line;
        document.CaretColumn = 1;
        document.CaretOffset = target.Start;
        SelectedDocument = document;
        RecordSourceJump(origin, document, target.Start);
        StatusText = $"Bookmark: {document.Title}, line {line}.";
        SourceNavigationRequested?.Invoke(new(document, target.Start));
    }

    internal BookmarkRow[] ReadBookmarkRows()
    {
        var rows = new List<BookmarkRow>();
        foreach (var document in Documents.Where(document => document.HasBookmarks))
        {
            var lines = document.BookmarkLines.ToHashSet();
            var path = document.SourcePath is { } source && Path.IsPathFullyQualified(WorkspaceFolderPath)
                ? Path.GetRelativePath(WorkspaceFolderPath, source) : document.SourcePath ?? "Unsaved draft";
            foreach (var item in SourceBookmarkLines.Read(document.Text))
            {
                if (!lines.Remove(item.Number)) continue;
                var content = document.Text.AsSpan(item.Start, item.End - item.Start).Trim();
                var preview = content.IsEmpty ? "(blank line)" : content.Length > 200 ? content[..200].ToString() + "..." : content.ToString();
                rows.Add(new(document, item.Number, document.TextRevision, document.SourcePathRevision, document.Title, path, preview));
                if (lines.Count == 0) break;
            }
        }
        return rows.ToArray();
    }

    internal bool IsCurrentBookmark(BookmarkRow row) => !_isDisposing && Documents.Contains(row.Document) &&
        row.Document.TextRevision == row.TextRevision && row.Document.SourcePathRevision == row.PathRevision &&
        row.Document.BookmarkLines.Contains(row.Line);

    private static WorkspaceTabBookmarks? CaptureTabBookmarks(string text, IReadOnlyCollection<int> lines) =>
        lines.Count is > 0 and <= WorkspaceTabBookmarks.MaxLines && text.Length <= WorkspaceSession.MaxDocumentCharacters
            ? new(HashSource(text), lines.ToArray()) : null;

    private static void RestoreTabBookmarks(DocumentTabViewModel document, WorkspaceTabBookmarks? bookmarks)
    {
        if (bookmarks is not { } retained || !retained.IsUsable() || document.Text.Length > WorkspaceSession.MaxDocumentCharacters ||
            !string.Equals(HashSource(document.Text), retained.SourceHash, StringComparison.OrdinalIgnoreCase))
            return;
        var wanted = retained.Lines.ToHashSet();
        var valid = SourceBookmarkLines.Read(document.Text).Where(item => wanted.Contains(item.Number))
            .Select(item => item.Number).Take(wanted.Count);
        document.ReplaceBookmarkLines(document.BookmarkLines.Concat(valid).Distinct().Order().ToArray());
    }
}

internal sealed record BookmarkRow(DocumentTabViewModel Document, int Line, long TextRevision, long PathRevision,
    string File, string Path, string Preview)
{
    public string Location => $"{File}:{Line}";
}
