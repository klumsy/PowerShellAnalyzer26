using System.Security;

namespace PowerShellAnalyzer.Application.Models;

public enum HostPromptKind { Text, SecureText, Choice }

public sealed record HostPromptChoice(int Index, string Label, string Help);

public sealed record HostPromptRequest(Guid Id, HostPromptKind Kind, string Title, string Message,
    IReadOnlyList<HostPromptChoice> Choices, int? DefaultChoice)
{
    public const int MaximumInputLength = 4096;
}

public abstract record HostPromptResponse
{
    private HostPromptResponse() { }

    public sealed record Line(string Value) : HostPromptResponse;
    public sealed record Secret(SecureString Value) : HostPromptResponse;
    public sealed record Choice(int Index) : HostPromptResponse;
}
