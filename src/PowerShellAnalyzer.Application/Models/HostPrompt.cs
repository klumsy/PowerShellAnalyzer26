using System.Security;

namespace PowerShellAnalyzer.Application.Models;

public enum HostPromptKind { Text, SecureText, Choice, Credential }

public sealed record HostPromptChoice(int Index, string Label, string Help);

public sealed record HostPromptCredential(string UserName, string TargetName, bool IsUserNameReadOnly,
    bool ValidateUserNameSyntax, bool AllowsGeneric, bool AllowsDomain);

public sealed record HostPromptRequest(Guid Id, HostPromptKind Kind, string Title, string Message,
    IReadOnlyList<HostPromptChoice> Choices, int? DefaultChoice)
{
    public const int MaximumInputLength = 4096;
    public const int MaximumUserNameLength = 256;

    public HostPromptCredential? Credential { get; init; }
}

public abstract record HostPromptResponse
{
    private HostPromptResponse() { }

    public sealed record Line(string Value) : HostPromptResponse;
    public sealed record Secret(SecureString Value) : HostPromptResponse;
    public sealed record Choice(int Index) : HostPromptResponse;
    // The caller retains ownership of Password; the broker copies it before accepting the reply.
    public sealed record Credential(string UserName, SecureString Password) : HostPromptResponse;
}
