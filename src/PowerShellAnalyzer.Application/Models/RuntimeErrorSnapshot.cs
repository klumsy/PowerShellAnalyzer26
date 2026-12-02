using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PowerShellAnalyzer.Application.Models;

public sealed record RuntimeErrorSnapshot(string Message, string ErrorId, string Category, string ExceptionType,
    string Invocation, string ScriptStack, RuntimeErrorSource? Source)
{
    public const int CaptureLimit = 32;
}

public sealed record RuntimeErrorSource(string? FilePath, int Line, int Column, string CapturedLine,
    int FirstColumn, bool IsClipped, string? SourceFingerprint)
{
    public const int SourceCharacterLimit = 512 * 1024;

    public static string? Fingerprint(string? text) => text is { Length: > 0 and <= SourceCharacterLimit }
        ? Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan()))) : null;
}
