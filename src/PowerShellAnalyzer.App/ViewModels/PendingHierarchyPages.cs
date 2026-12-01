using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

// UI-thread only. Keep confirmed readbacks only as long as an older page can publish.
internal sealed class PendingHierarchyPages
{
    private readonly List<Action<object?, HierarchicalResultNodeViewModel>> _edits = [];
    private int _pending;

    public int BeginRead()
    {
        _pending++;
        return _edits.Count;
    }

    public void RecordEdit(object owner, ObjectInspectionSnapshot? before, ObjectInspectionEntry confirmed, string? caption)
    {
        if (_pending == 0 || confirmed is not { IsDirectNote: true, IsError: false, RawValue: { } value, ValueType: { } type } ||
            ResultHierarchyProjection.GetScalarType(value) != type ||
            before?.SummaryEntries.FirstOrDefault(entry => entry.Name == confirmed.Name &&
                entry is { IsDirectNote: true, IsError: false }) is not { RawValue: { } previous } ||
            ResultHierarchyProjection.GetScalarType(previous) != type)
        {
            return;
        }

        var member = confirmed.Name;
        var text = confirmed.Value;
        var previousCaption = before.PassiveObjectIdentity;
        _edits.Add((parent, child) =>
        {
            if (ReferenceEquals(parent, owner) && child.CapturedScalarNoteType == type && child.Name == member &&
                SameStoredValue(child.RawValue, previous))
            {
                child.RefreshCapturedScalarNote(value, text);
            }
            if (caption is not null && previousCaption is not null && child.HasPassiveObjectCaption &&
                ReferenceEquals(child.RawValue, owner) && child.Contents == previousCaption)
            {
                child.RefreshContents(caption);
            }
        });
    }

    public void RecordCollectionEdit(IResultHierarchyCollectionEdit edit)
    {
        if (_pending > 0)
        {
            _edits.Add((parent, child) =>
            {
                if (ReferenceEquals(parent, edit.Owner))
                {
                    edit.Apply(child);
                }
            });
        }
    }

    public void CompleteRead(int start, object? parent, IReadOnlyList<HierarchicalResultNodeViewModel>? page)
    {
        if (page is not null)
        {
            for (var i = start; i < _edits.Count; i++)
            {
                foreach (var child in page)
                {
                    _edits[i](parent, child);
                }
            }
        }

        if (--_pending == 0)
        {
            _edits.Clear();
        }
    }

    private static bool SameStoredValue(object? captured, object previous)
    {
        var left = captured is PSObject capturedWrapper ? capturedWrapper.BaseObject : captured;
        var right = previous is PSObject previousWrapper ? previousWrapper.BaseObject : previous;
        if (left is null || left.GetType() != right?.GetType())
        {
            return false;
        }

        return (left, right) switch
        {
            (double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b),
            (float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b),
            (decimal a, decimal b) => SameDecimalBits(a, b),
            (DateTime a, DateTime b) => a.ToBinary() == b.ToBinary(),
            (DateTimeOffset a, DateTimeOffset b) => a.EqualsExact(b),
            _ => Equals(left, right)
        };
    }

    private static bool SameDecimalBits(decimal left, decimal right)
    {
        Span<int> a = stackalloc int[4];
        Span<int> b = stackalloc int[4];
        decimal.GetBits(left, a);
        decimal.GetBits(right, b);
        return a.SequenceEqual(b);
    }
}
