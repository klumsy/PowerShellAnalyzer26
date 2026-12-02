namespace PowerShellAnalyzer.Application.Models;

// Values 0-13 mirror PowerShell's CompletionResultType without an SDK dependency.
public enum CompletionKind
{
    Text = 0,
    History = 1,
    Command = 2,
    ProviderItem = 3,
    ProviderContainer = 4,
    Property = 5,
    Method = 6,
    ParameterName = 7,
    ParameterValue = 8,
    Variable = 9,
    Namespace = 10,
    Type = 11,
    Keyword = 12,
    DynamicKeyword = 13,
    Event = 100
}

public sealed record CompletionItem(
    string CompletionText,
    string ListItemText,
    string ToolTip,
    int ReplacementIndex = -1,
    int ReplacementLength = -1,
    CompletionKind Kind = CompletionKind.Text)
{
    public bool ReuseExistingInvocationOperator { get; init; }
    public string? VerifiedParameterValueInsertion { get; init; }
    public bool JoinsExistingArrayValue { get; init; }
    public bool SeparateFollowingArgument { get; init; }
    public bool BlocksNamedArgumentInsertion { get; init; }
    public IDefinitionDiskWitness? SourceDiskWitness { get; init; }

    public bool IsBlockedAtCaret(int caret) => ReplacementIndex > caret || JoinsExistingArrayValue || BlocksNamedArgumentInsertion;
}

public sealed record CommandTextEditResult(string Text, int CaretIndex);
