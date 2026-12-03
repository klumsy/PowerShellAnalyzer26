using System.Security;

namespace PowerShellAnalyzer.Application.Models;

public enum HostPromptKind { Text, SecureText, Choice, Credential, Structured, MultipleChoice, RawKey }

public enum HostPromptFieldKind { Text, Int32, Boolean, SecureText, Credential }

public sealed record HostPromptField(string Name, string Label, string Help, HostPromptFieldKind Kind,
    bool HasDefault, bool IsRequired)
{
    public bool IsCollection { get; init; }
}

public sealed record HostPromptChoice(int Index, string Label, string Help);

public sealed record HostRawKeyInput(bool IncludeKeyDown, bool IncludeKeyUp, bool NoEcho, bool AllowCtrlC);

[Flags]
public enum HostKeyState
{
    None = 0, RightAlt = 1, LeftAlt = 2, RightCtrl = 4, LeftCtrl = 8, Shift = 16,
    EnhancedKey = 256
}

public sealed record HostPromptCredential(string UserName, string TargetName, bool IsUserNameReadOnly,
    bool ValidateUserNameSyntax, bool AllowsGeneric, bool AllowsDomain)
{
    public static bool IsValidUserName(string? userName, bool validateSyntax)
    {
        if (userName is not { Length: > 0 and <= HostPromptRequest.MaximumUserNameLength } ||
            string.IsNullOrWhiteSpace(userName) || userName.Any(char.IsControl))
        {
            return false;
        }
        if (!validateSyntax)
        {
            return true;
        }

        // Check the shape of a bare name, DOMAIN\user, or user@domain, not account or DNS rules.
        var name = userName.AsSpan();
        var separator = name.IndexOfAny('\\', '@');
        if (separator < 0)
        {
            return IsNamePart(name);
        }

        var suffix = name[(separator + 1)..];
        return IsNamePart(name[..separator]) && IsNamePart(suffix) && !suffix.ContainsAny('\\', '@');
    }

    private static bool IsNamePart(ReadOnlySpan<char> part) =>
        !part.IsEmpty && !char.IsWhiteSpace(part[0]) && !char.IsWhiteSpace(part[^1]);
}

public sealed record HostPromptRequest(Guid Id, HostPromptKind Kind, string Title, string Message,
    IReadOnlyList<HostPromptChoice> Choices, int? DefaultChoice)
{
    public const int MaximumInputLength = 4096;
    public const int MaximumUserNameLength = 256;
    public const int MaximumCollectionItems = 32;

    public HostPromptCredential? Credential { get; init; }
    public IReadOnlyList<HostPromptField> Fields { get; init; } = [];
    public IReadOnlyList<int> DefaultChoices { get; init; } = [];
    public HostRawKeyInput? RawKey { get; init; }
}

public abstract record HostPromptResponse
{
    private HostPromptResponse() { }

    public sealed record Line(string Value) : HostPromptResponse;
    public sealed record Secret(SecureString Value) : HostPromptResponse;
    public sealed record Choice(int Index) : HostPromptResponse;
    public sealed record MultipleChoice(IReadOnlyList<int> Indices) : HostPromptResponse;
    public sealed record Key(int VirtualKeyCode, char Character, HostKeyState State, bool KeyDown) : HostPromptResponse
    {
        public bool IsControlC => VirtualKeyCode == 0x43 &&
            (State & (HostKeyState.LeftCtrl | HostKeyState.RightCtrl)) != 0 &&
            (State & (HostKeyState.LeftAlt | HostKeyState.RightAlt)) == 0;
    }
    // The caller retains ownership of Password; the broker copies it before accepting the reply.
    public sealed record Credential(string UserName, SecureString Password) : HostPromptResponse;
    // Values are ordered like the request fields. The broker copies any submitted secure strings.
    public sealed record Fields(IReadOnlyList<HostPromptFieldValue> Values) : HostPromptResponse;
}

public abstract record HostPromptFieldValue
{
    private HostPromptFieldValue() { }

    public sealed record Text(string Value) : HostPromptFieldValue;
    public sealed record Boolean(bool Value) : HostPromptFieldValue;
    public sealed record Secret(SecureString Value) : HostPromptFieldValue;
    public sealed record Credential(string UserName, SecureString Password) : HostPromptFieldValue;
    public sealed record Items(IReadOnlyList<HostPromptFieldValue> Values) : HostPromptFieldValue;
    public sealed record Default : HostPromptFieldValue;
    public sealed record Omit : HostPromptFieldValue;
}
