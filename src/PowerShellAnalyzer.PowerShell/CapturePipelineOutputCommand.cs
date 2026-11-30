using System.Management.Automation;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

[Cmdlet(VerbsData.Publish, "PSAResult")]
internal sealed class CapturePipelineOutputCommand : Cmdlet
{
    private const int MaxBagDepth = 4;
    private const int MaxScannedMembers = 64;

    internal static CmdletInfo CommandInfo { get; } = new("Publish-PSAResult", typeof(CapturePipelineOutputCommand));

    [Parameter(Mandatory = true)]
    public Action<PSObject?> Capture { get; set; } = null!;

    [Parameter(ValueFromPipeline = true)]
    public PSObject? InputObject { get; set; }

    protected override void ProcessRecord()
    {
        Capture(InputObject);
        WriteObject(GetTranscriptValue(InputObject), enumerateCollection: false);
    }

    private static object? GetTranscriptValue(PSObject? input)
    {
        if (SensitiveOutputDisplay.GetMarker(input) is { } marker)
        {
            return marker;
        }

        if (input is not { BaseObject: PSCustomObject })
        {
            return input;
        }

        // Only this formatter path is guarded: the root counts as one bag level, and all
        // visited bags share one member budget. Without a match, even a partial scan passes through.
        BagPath ancestors = default;
        NoteBuffer notes = default;
        var remaining = MaxScannedMembers;
        return ProjectBag(input, depth: 0, ancestors, notes, ref remaining).Value;
    }

    private static FormatterValue ProjectBag(PSObject bag, int depth, Span<PSObject?> ancestors,
        Span<ScannedNote> notes, ref int remaining)
    {
        if (depth == ancestors.Length || remaining == 0)
        {
            return new(bag, Incomplete: true);
        }

        // PSCustomObject's base is a shared marker, not the identity of the property bag.
        foreach (var ancestor in ancestors[..depth])
        {
            if (ReferenceEquals(ancestor, bag))
            {
                return new(bag, Incomplete: true);
            }
        }
        ancestors[depth] = bag;

        var noteCount = 0;
        var changed = false;
        var incomplete = false;
        using var members = bag.Properties.GetEnumerator();
        while (remaining > 0 && members.MoveNext())
        {
            remaining--;
            var property = members.Current;
            if (property.GetType() != typeof(PSNoteProperty))
            {
                continue;
            }

            // Only exact stored notes are read. Reserve their slots before sharing the unused
            // scratch space with a child; a child needs its slots only until it returns.
            var value = property.Value;
            var projected = SensitiveOutputDisplay.GetMarker(value) is { } marker
                ? new FormatterValue(marker, Changed: true)
                : value is PSObject { BaseObject: PSCustomObject } child
                    ? ProjectBag(child, depth + 1, ancestors, notes[(noteCount + 1)..], ref remaining)
                    : new FormatterValue(value);
            notes[noteCount++] = new(property.Name, projected);
            changed |= projected.Changed;
            incomplete |= projected.Incomplete;
        }

        if (!changed)
        {
            return new(bag, Incomplete: incomplete || remaining == 0);
        }

        // Do not reintroduce an original bag through a cycle or limit edge in a rewritten branch.
        var projection = new PSObject();
        foreach (var (name, value) in notes[..noteCount])
        {
            projection.Properties.Add(new PSNoteProperty(name, value.Incomplete ? "<unscanned bag>" : value.Value));
        }

        return new(projection, Changed: true);
    }

    private readonly record struct FormatterValue(object? Value, bool Changed = false, bool Incomplete = false);
    private readonly record struct ScannedNote(string Name, FormatterValue Value);

    [InlineArray(MaxBagDepth)]
    private struct BagPath { private PSObject? _element; }

    [InlineArray(MaxScannedMembers)]
    private struct NoteBuffer { private ScannedNote _element; }
}
