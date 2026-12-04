using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    internal const int CommandHistoryLimit = 500;
    internal const int CommandHistoryCharacterLimit = 1024 * 1024;
    private readonly List<CommandHistoryEntry> _commandHistory = [];
    private int _commandHistoryCharacters;
    private int _historyIndex = -1;
    private string? _historyDraft;
    private int _historyDraftCaret;
    private bool _applyingHistory;

    internal bool IsNavigatingCommandHistory => _historyIndex >= 0;

    public void AddCommandToHistory(string commandText) => AddCommandToHistory(commandText, isDebugger: false);

    internal void AddCommandToHistory(string commandText, bool isDebugger)
    {
        if (string.IsNullOrWhiteSpace(commandText)) return;
        ResetCommandHistoryNavigation();
        if (commandText.Length > CommandHistoryCharacterLimit) return;
        if (_commandHistory.Count != 0 && _commandHistory[^1] is var previous &&
            previous.IsDebugger == isDebugger && previous.Text == commandText)
            return;

        _commandHistory.Add(new(commandText, isDebugger));
        _commandHistoryCharacters += commandText.Length;
        while (_commandHistory.Count > CommandHistoryLimit || _commandHistoryCharacters > CommandHistoryCharacterLimit)
        {
            _commandHistoryCharacters -= _commandHistory[0].Text.Length;
            _commandHistory.RemoveAt(0);
        }
    }

    internal IReadOnlyList<CommandHistoryEntry> CaptureCommandHistory() => [.. Enumerable.Reverse(_commandHistory)];

    internal bool TryRecallCommand(CommandHistoryEntry entry)
    {
        var index = _commandHistory.FindIndex(item => ReferenceEquals(item, entry));
        if (index < 0) return false;
        RememberHistoryDraft();
        _historyIndex = index;
        ApplyHistoryText(entry.Text, entry.Text.Length);
        return true;
    }

    internal void RecallSavedCommand(SavedReplCommand entry)
    {
        RememberHistoryDraft();
        _historyIndex = _commandHistory.Count;
        ApplyHistoryText(entry.Text, entry.Text.Length);
    }

    public bool TryMoveHistory(int direction)
    {
        if (direction is not (-1 or 1) || (_historyIndex < 0 && direction > 0) || (_commandHistory.Count == 0 && direction < 0))
            return false;
        RememberHistoryDraft();
        var index = _historyIndex < 0 ? _commandHistory.Count : _historyIndex;
        _historyIndex = Math.Clamp(index + direction, 0, _commandHistory.Count);
        if (_historyIndex == _commandHistory.Count)
        {
            ApplyHistoryText(_historyDraft ?? string.Empty, _historyDraftCaret);
            ResetCommandHistoryNavigation();
        }
        else
        {
            var text = _commandHistory[_historyIndex].Text;
            ApplyHistoryText(text, text.Length);
        }
        return true;
    }

    private void RememberHistoryDraft()
    {
        if (_historyIndex >= 0) return;
        _historyDraft = CommandText;
        _historyDraftCaret = Math.Clamp(CommandCaretIndex, 0, CommandText.Length);
    }

    private void ApplyHistoryText(string text, int caret)
    {
        _applyingHistory = true;
        try
        {
            CommandText = text;
            CommandCaretIndex = caret;
        }
        finally { _applyingHistory = false; }
    }

    private void ResetCommandHistoryNavigation()
    {
        _historyIndex = -1;
        _historyDraft = null;
        _historyDraftCaret = 0;
    }
}

internal sealed class CommandHistoryEntry(string text, bool isDebugger, SavedReplCommand? saved = null)
{
    public string Text { get; } = text;
    public bool IsDebugger { get; } = isDebugger;
    public SavedReplCommand? Saved { get; } = saved;
    public string SourceLabel => Saved is { } command ? $"Saved: {command.Runspace}" : IsDebugger ? "Debug Console" : "Console";
    public string Preview => Text.Length <= 240 ? Text.ReplaceLineEndings(" ") : Text[..240].ReplaceLineEndings(" ") + "...";
}
