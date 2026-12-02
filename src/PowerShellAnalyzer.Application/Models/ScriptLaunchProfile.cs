namespace PowerShellAnalyzer.Application.Models;

public sealed record ScriptLaunchProfile(string Name, ScriptLaunchOptions Options)
{
    public const int MaximumNameLength = 64;

    public static bool IsValidName(string? name) =>
        name is { Length: > 0 and <= MaximumNameLength } &&
        name == name.Trim() && !name.Any(char.IsControl);
}

public sealed record ScriptLaunchProfileSet(Guid Revision, IReadOnlyList<ScriptLaunchProfile> Profiles)
{
    public const int MaximumProfiles = 16;
    public static ScriptLaunchProfileSet Empty { get; } = new(Guid.Empty, []);
}
