using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class PipelineOutputRecorder
{
    internal const int MaximumRows = 128;
    private const int MaximumPreviewLength = 320;
    private readonly List<CapturedPipelineObject> _rows = [];
    private DebuggerLocalStructureCapture _structure = CreateStructureRecorder();
    private int _total;

    internal void Add(object? value, string? passiveIdentity = null)
    {
        var number = ++_total;
        if (_rows.Count >= MaximumRows) return;

        var type = "Unknown";
        var typeLabel = type;
        try
        {
            var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
            type = Clip(raw?.GetType().FullName ?? "null");
            typeLabel = Clip(raw?.GetType().Name ?? "null");
            var marker = SensitiveOutputDisplay.GetMarker(value);
            var structure = marker is null ? _structure.Capture(value) : null;
            var preview = marker ?? structure?.Summary ?? DebuggerLocalPreview.Describe(raw).DisplayValue ?? "<type only>";
            if (raw is PSCustomObject && structure is not null)
            {
                var labels = structure.Members.Where(member => member.Children.Count == 0 && member.TypeName is
                        "System.String" or "System.Boolean" or "System.Int32" or "System.Int64" or "System.Double" or "System.Decimal")
                    .Take(2).Select(member => $"{member.Name}: {member.Value}").ToArray();
                if (labels.Length > 0) preview = string.Join("   |   ", labels);
            }
            if (preview == "<type only>" && !string.IsNullOrEmpty(passiveIdentity) && passiveIdentity != typeLabel)
                preview = passiveIdentity;
            CapturedOutputShape? shape = null;
            if (marker is null && raw is PSCustomObject && structure is not null)
            {
                var fields = structure.Members.Select(member => member.ComparableField).OfType<CapturedOutputField>().ToArray();
                shape = new(structure.IsShapeComplete && fields.Length == structure.Members.Count, fields);
            }
            else if (marker is null && CapturedScalarOutput.Read(raw) is { } captured)
                shape = new(true, [new("Value", captured)]);
            _rows.Add(new(number, type, typeLabel, Clip(preview), structure?.Members ?? []) { ComparableShape = shape });
        }
        catch (Exception)
        {
            // A changing object must not retire the pipeline event stream.
            _rows.Add(new(number, type, typeLabel, "<unavailable during capture>", []));
        }
    }

    internal void Clear()
    {
        _rows.Clear();
        _total = 0;
        _structure = CreateStructureRecorder();
    }

    internal PipelineOutputCapture? Finish() => _rows.Count == 0 ? null : new(_total, Array.AsReadOnly(_rows.ToArray()));

    private static DebuggerLocalStructureCapture CreateStructureRecorder() => new(
        allowMemberWatch: false, includeTypeMetadata: false, captureOutputFields: true);

    internal static string Clip(string value)
    {
        var end = value.Length > MaximumPreviewLength ? MaximumPreviewLength - 3 : value.Length;
        if (end < value.Length && char.IsHighSurrogate(value[end - 1])) end--;
        var text = value[..end];
        return end == value.Length ? text : text + "...";
    }
}
