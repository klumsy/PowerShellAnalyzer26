using System.Text.Json;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

internal sealed class WatchSetFileTransfer
{
    private CancellationTokenSource? _request;

    public void Cancel() => _request?.Cancel();

    public async Task RunAsync(Window window, bool export, Func<Task<string?>> pick, Func<bool> isCurrent,
        Func<DebuggerWatchSetEntry[]> capture, Func<IReadOnlyList<DebuggerWatchSetEntry>, int> merge, Action<string> report)
    {
        if (_request is not null || !isCurrent()) return;
        if (App.Services?.GetService<IDebuggerWatchSetStore>() is not { } store)
        {
            report("Watch set file access is unavailable.");
            return;
        }
        var snapshot = export ? capture() : null;
        if (snapshot is { Length: 0 })
        {
            report("Add a watch expression before exporting a set.");
            return;
        }
        if (snapshot is { Length: > DebuggerWatchSet.MaxEntries })
        {
            report($"A watch set holds up to {DebuggerWatchSet.MaxEntries} expressions.");
            return;
        }

        using var request = new CancellationTokenSource();
        _request = request;
        window.Closed += Retire;
        window.DataContextChanged += Retire;
        try
        {
            var path = await pick();
            if (string.IsNullOrWhiteSpace(path) || !CanApply()) return;
            if (snapshot is not null)
            {
                await store.WriteNewAsync(path, snapshot, request.Token);
                if (CanApply()) report($"Exported {snapshot.Length} watch expressions to {Path.GetFileName(path)}.");
            }
            else
            {
                var entries = await store.ReadAsync(path, request.Token);
                if (!CanApply()) return;
                var count = merge(entries);
                report(count == 0 ? "All expressions in this set are already in Watch." :
                    $"Imported {count} disabled watch {(count == 1 ? "expression" : "expressions")}. Review before enabling.");
            }
        }
        catch (OperationCanceledException)
        {
            // Native picker or retired view.
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (CanApply()) report($"Could not {(export ? "export" : "import")} watch set: {error.Message}");
        }
        finally
        {
            window.Closed -= Retire;
            window.DataContextChanged -= Retire;
            _request = null;
        }

        bool CanApply() => !request.IsCancellationRequested && window.IsVisible && isCurrent();
        void Retire(object? sender, EventArgs args) => request.Cancel();
    }
}
