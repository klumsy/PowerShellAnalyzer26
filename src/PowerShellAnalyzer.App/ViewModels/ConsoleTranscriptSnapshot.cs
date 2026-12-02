using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class ConsoleTranscriptSnapshot
{
    private sealed record Block(string Input, OutputEntryViewModel[] Entries, string? CompletionPrompt);
    private readonly Block[] _blocks;

    private ConsoleTranscriptSnapshot(Block[] blocks) => _blocks = blocks;

    internal static ConsoleTranscriptSnapshot? Capture(RunspaceTabViewModel owner)
    {
        if (owner.TranscriptBlocks.Count == 0) return null;

        return new(owner.TranscriptBlocks.Select(block =>
            new Block(block.InputDisplay, block.Entries.ToArray(), block.CompletionPromptText)).ToArray());
    }

    internal Task WriteNewAsync(string path, CancellationToken token = default) =>
        Task.Run(() => SourcePublicationFiles.WriteNewAsync(path, WriteAsync, token), token);

    private async Task WriteAsync(StreamWriter writer, CancellationToken token)
    {
        foreach (var block in _blocks)
        {
            await writer.WriteLineAsync(block.Input.AsMemory(), token).ConfigureAwait(false);
            foreach (var entry in block.Entries)
            {
                // Export exactly the display projection, never the live object behind the row.
                if (entry.TranscriptTextLength > 0)
                    await writer.WriteLineAsync(entry.TranscriptText.AsMemory(), token).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(block.CompletionPrompt))
                await writer.WriteLineAsync(block.CompletionPrompt.AsMemory(), token).ConfigureAwait(false);
        }
    }
}
