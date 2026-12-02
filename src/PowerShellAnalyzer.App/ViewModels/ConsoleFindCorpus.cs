namespace PowerShellAnalyzer.App.ViewModels;

internal enum ConsoleFindSection { Command, Output, Prompt }

internal sealed record ConsoleFindHit(ConsoleTranscriptBlockViewModel Block, ConsoleFindSection Section,
    int EntryIndex, OutputEntryViewModel? Entry, int Offset);

internal sealed class ConsoleFindCorpus
{
    private const int MaxBlocks = 1024;
    private const int MaxEntries = 60_000;
    private const int MaxCharacters = 16 * 1024 * 1024;
    private const int MaxHits = 1000;
    private readonly List<CapturedBlock> _blocks = [];
    private bool _partial;

    internal static ConsoleFindCorpus Capture(RunspaceTabViewModel runspace)
    {
        var corpus = new ConsoleFindCorpus();
        var remaining = MaxEntries;
        var blocks = runspace.TranscriptBlocks;
        var first = Math.Max(0, blocks.Count - MaxBlocks);
        corpus._partial = first > 0;
        for (var i = blocks.Count - 1; i >= first; i--)
        {
            var block = blocks[i];
            var count = Math.Min(remaining, block.Entries.Count);
            var skip = block.Entries.Count - count;
            var entries = new OutputEntryViewModel[count];
            for (var index = 0; index < count; index++)
                entries[index] = block.Entries[skip + index];
            corpus._blocks.Add(new(block, block.InputDisplay, block.CompletionPromptText, skip, entries));
            remaining -= count;
            corpus._partial |= skip > 0;
            if (remaining == 0)
            {
                corpus._partial |= i > first;
                break;
            }
        }
        return corpus;
    }

    internal (ConsoleFindHit[] Hits, bool Partial) Find(string query, CancellationToken token)
    {
        if (query.Length == 0) return ([], _partial);
        var hits = new List<ConsoleFindHit>();
        var remaining = MaxCharacters;
        var partial = _partial;
        foreach (var block in _blocks)
        {
            Search(block, block.Prompt, ConsoleFindSection.Prompt);
            for (var i = block.Entries.Length - 1; i >= 0 && CanContinue(); i--)
            {
                var entry = block.Entries[i];
                Search(block, entry.TranscriptText, ConsoleFindSection.Output, block.FirstEntry + i, entry);
            }
            Search(block, block.Command, ConsoleFindSection.Command);
            if (!CanContinue()) { partial = true; break; }
        }
        hits.Reverse();
        return (hits.ToArray(), partial);

        bool CanContinue() => remaining > 0 && hits.Count < MaxHits;

        void Search(CapturedBlock block, string? text, ConsoleFindSection section,
            int entryIndex = -1, OutputEntryViewModel? entry = null)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(text) || !CanContinue()) return;
            var start = Math.Max(0, text.Length - remaining);
            remaining -= text.Length - start;
            for (var end = text.Length; end - start >= query.Length && hits.Count < MaxHits;)
            {
                var relative = text.AsSpan(start, end - start).LastIndexOf(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (relative < 0) break;
                end = start + relative;
                hits.Add(new(block.Block, section, entryIndex, entry, end));
            }
        }
    }

    internal static int LocateOffset(ConsoleFindHit hit)
    {
        if (hit.Section != ConsoleFindSection.Output) return hit.Offset;
        var entries = hit.Block.Entries;
        if ((uint)hit.EntryIndex >= (uint)entries.Count || !ReferenceEquals(entries[hit.EntryIndex], hit.Entry))
            return -1;
        var result = hit.Offset;
        for (var i = 0; i < hit.EntryIndex; i++)
        {
            var length = entries[i].TranscriptTextLength;
            if (length > 0) result += length + Environment.NewLine.Length;
        }
        return result;
    }

    private sealed record CapturedBlock(ConsoleTranscriptBlockViewModel Block, string Command, string? Prompt,
        int FirstEntry, OutputEntryViewModel[] Entries);
}
