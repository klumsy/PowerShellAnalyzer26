namespace PowerShellAnalyzer.Application.Models;

public sealed record SavedCommandHistory(bool Enabled, IReadOnlyList<SavedReplCommand> Commands)
{
    public const int MaximumCommands = 200;
    public const int MaximumCommandLength = 8192;
    public const int MaximumTotalCharacters = 32768;
    public static SavedCommandHistory Disabled { get; } = new(false, []);

    public SavedCommandHistory Record(string text, string runspace)
    {
        if (!Enabled || !SavedReplCommand.CanSaveText(text)) return this;
        var label = SavedReplCommand.IsValidLabel(runspace) ? runspace : "Console";
        if (Commands.FirstOrDefault() is { } first && first.Text == text && first.Runspace == label) return this;
        var commands = new List<SavedReplCommand> { new(text, label) };
        var remaining = MaximumTotalCharacters - text.Length;
        foreach (var previous in Commands)
        {
            if (previous.Text == text && previous.Runspace == label) continue;
            if (commands.Count == MaximumCommands || previous.Text.Length > remaining) break;
            commands.Add(previous);
            remaining -= previous.Text.Length;
        }
        return new(true, commands.AsReadOnly());
    }
}

public sealed record SavedReplCommand(string Text, string Runspace)
{
    public static bool CanSaveText(string? text) => text is { Length: > 0 and <= SavedCommandHistory.MaximumCommandLength } &&
        !char.IsWhiteSpace(text[0]) && !text.Contains('\0') && HasValidUnicode(text);

    public static bool IsValidLabel(string? label) => label is { Length: > 0 and <= 64 } &&
        !label.Any(char.IsControl) && HasValidUnicode(label);

    private static bool HasValidUnicode(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsSurrogate(text[index]) && (index + 1 == text.Length || !char.IsSurrogatePair(text, index))) return false;
            if (char.IsHighSurrogate(text[index])) index++;
        }
        return true;
    }
}
