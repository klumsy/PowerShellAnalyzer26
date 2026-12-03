namespace PowerShellAnalyzer.Application.Models;

public enum WorkspaceTextEncoding { Utf8, Utf8Bom, Utf16LittleEndian, Utf16BigEndian, Utf32LittleEndian, Utf32BigEndian }

public sealed record WorkspaceDocumentText(string Text, WorkspaceTextEncoding? Encoding = null)
{
    // A literal U+FEFF at offset zero needs a separate preamble to survive an open/save round trip.
    public WorkspaceTextEncoding EncodingForWrite => (Encoding is null or WorkspaceTextEncoding.Utf8) && Text.StartsWith('\uFEFF')
        ? WorkspaceTextEncoding.Utf8Bom : Encoding ?? WorkspaceTextEncoding.Utf8;

    public bool HasEncodingChangeFrom(WorkspaceDocumentText baseline) =>
        Encoding is not null && baseline.Encoding is not null && Encoding != baseline.Encoding;

    public static string EncodingLabel(WorkspaceTextEncoding? encoding) => encoding switch
    {
        WorkspaceTextEncoding.Utf8 => "UTF-8",
        WorkspaceTextEncoding.Utf8Bom => "UTF-8 BOM",
        WorkspaceTextEncoding.Utf16LittleEndian => "UTF-16 LE",
        WorkspaceTextEncoding.Utf16BigEndian => "UTF-16 BE",
        WorkspaceTextEncoding.Utf32LittleEndian => "UTF-32 LE",
        WorkspaceTextEncoding.Utf32BigEndian => "UTF-32 BE",
        _ => "Unknown encoding"
    };
}

public readonly record struct WorkspaceDocumentWriteResult(WorkspaceFileWriteResult Result, WorkspaceTextEncoding? Encoding = null);
