using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IEditorAppearanceStore _editorAppearanceStore;
    private EditorAppearance _editorAppearance = EditorAppearance.Default;
    private bool _editorAppearanceLoaded;
    private Task _editorAppearanceWrite = Task.CompletedTask;
    private long _editorAppearanceRevision;

    public EditorAppearance EditorAppearance
    {
        get => _editorAppearance;
        private set => SetProperty(ref _editorAppearance, value);
    }

    public bool EditorAppearanceLoaded
    {
        get => _editorAppearanceLoaded;
        private set => SetProperty(ref _editorAppearanceLoaded, value);
    }

    private async Task LoadEditorAppearanceAsync()
    {
        var appearance = await Task.Run(() => _editorAppearanceStore.LoadAsync(_artifactRoot)).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isDisposing) return;
            EditorAppearance = appearance;
            EditorAppearanceLoaded = true;
        });
    }

    internal void ApplyEditorAppearance(EditorAppearance appearance)
    {
        if (_isDisposing || !EditorAppearanceLoaded || !appearance.IsValid ||
            EditorAppearance == appearance) return;

        EditorAppearance = appearance;
        var revision = Interlocked.Increment(ref _editorAppearanceRevision);
        var previous = _editorAppearanceWrite;
        _editorAppearanceWrite = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            if (revision != Interlocked.Read(ref _editorAppearanceRevision)) return;
            try
            {
                await _editorAppearanceStore.SaveAsync(_artifactRoot, appearance).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!_isDisposing && revision == _editorAppearanceRevision)
                        StatusText = "Editor appearance changed for this session, but could not be saved.";
                });
            }
        });
    }
}
