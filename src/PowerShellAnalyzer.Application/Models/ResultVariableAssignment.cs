namespace PowerShellAnalyzer.Application.Models;

public abstract record ResultVariableContext;

public enum ResultVariableAssignment
{
    Unavailable,
    Stored,
    ExistingVariable,
    InvalidName
}

public static class ResultVariableName
{
    public static string? Normalize(string? text)
    {
        if (text is null) return null;
        var name = text.Trim();
        if (name.StartsWith('$')) name = name[1..];
        return name.Length is > 0 and <= 64 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
            name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_') ? name : null;
    }
}
