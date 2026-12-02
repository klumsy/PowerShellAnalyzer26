namespace PowerShellAnalyzer.Application.Models;

public abstract record ProviderLocationContext;

public sealed record ProviderLocationChange(string? Path, string? Error)
{
    public static ProviderLocationChange Unavailable { get; } =
        new(null, "The runspace is no longer idle. Try again after execution finishes.");
}

public sealed record RunspacePromptInfo(string Text, string? Location = null);
