using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.App.Views;

public partial class SourcePublicationWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private SourcePublication? _publication;
    private SourcePublicationRequest? _request;
    private IWorkspacePathPicker? _picker;
    private SourcePublicationFiles? _files;
    private bool _working;

    internal Func<string, Task<bool>>? OpenPrintFile { get; set; }

    public SourcePublicationWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => await PrepareAsync();
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    internal void Initialize(SourcePublicationRequest request, IWorkspacePathPicker picker, SourcePublicationFiles files)
    {
        _request = request;
        _picker = picker;
        _files = files;
        SourceTitle.Text = request.Title;
        SourceSelectionOnly.IsVisible = request.Length.HasValue;
        SourceSelectionOnly.IsChecked = request.Length.HasValue;
    }

    private async void OnScopeChanged(object? sender, RoutedEventArgs e)
    {
        if (IsVisible) await PrepareAsync();
    }

    private async Task PrepareAsync()
    {
        if (_working || _request is not { } request) return;
        _publication = null;
        SourcePreview.ItemsSource = null;
        SourceScope.Text = "Preparing source snapshot...";
        await WithOperationAsync("Preparing preview...", async token =>
        {
            var selected = SourceSelectionOnly.IsChecked == true ? request : request with { Start = 0, Length = null };
            var publication = await Task.Run(() => SourcePublisher.Prepare(selected, token), token);
            token.ThrowIfCancellationRequested();
            _publication = publication;
            SourceScope.Text = publication.Scope;
            SourcePreview.ItemsSource = publication.Lines;
            SourceStatus.Text = "Only this snapshot will be copied, exported, or printed.";
        });
    }

    private async void OnCopyRichClick(object? sender, RoutedEventArgs e) => await CopyAsync();

    private Task CopyAsync() => WithOperationAsync("Building rich clipboard formats...", async token =>
    {
        if (_publication is not { } publication || Clipboard is not { } clipboard) return;
        var (html, rtf) = await Task.Run(() => (SourcePublisher.HtmlFragment(publication), SourcePublisher.RichText(publication)), token);
        token.ThrowIfCancellationRequested();
        await clipboard.SetDataAsync(SourceRichClipboard.Create(publication.Text, html, rtf));
        await clipboard.FlushAsync();
        SourceStatus.Text = "Copied with syntax colors and a plain-text fallback.";
    });

    private async void OnExportHtmlClick(object? sender, RoutedEventArgs e) => await ExportAsync(rtf: false);
    private async void OnExportRtfClick(object? sender, RoutedEventArgs e) => await ExportAsync(rtf: true);

    private Task ExportAsync(bool rtf) => WithOperationAsync("Preparing export...", async token =>
    {
        if (_publication is not { } publication || _picker is not { } picker) return;
        var extension = rtf ? ".rtf" : ".html";
        var path = await picker.PickSourceExportPathAsync(this, publication.Title + extension, rtf);
        if (path is null)
        {
            SourceStatus.Text = "Export canceled.";
            return;
        }
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Choose a {extension} destination. The source script will not be overwritten.");

        try
        {
            await Task.Run(() => SourcePublicationFiles.WriteNewAsync(path,
                rtf ? SourcePublisher.RichText(publication) : SourcePublisher.HtmlDocument(publication), token), token);
        }
        catch (IOException) when (File.Exists(path) || Directory.Exists(path))
        {
            throw new InvalidDataException("That destination already exists. Choose a new file name.");
        }
        SourceStatus.Text = $"Exported to {Path.GetFileName(path)}.";
    });

    private async void OnPrintClick(object? sender, RoutedEventArgs e) => await WithOperationAsync("Preparing a local print preview...", async token =>
    {
        if (_publication is not { } publication || _files is not { } files) return;
        var path = await Task.Run(() => files.WritePrintPreviewAsync(SourcePublisher.HtmlDocument(publication), token), token);
        token.ThrowIfCancellationRequested();
        var opened = await (OpenPrintFile ?? LaunchFileAsync)(path);
        SourceStatus.Text = opened ? "Use the browser's Print command. The local preview is removed when you quit PowerShell Analyzer."
            : "No browser could open the local preview. Export HTML to print it manually.";
    });

    private async Task<bool> LaunchFileAsync(string path)
    {
        using var file = await StorageProvider.TryGetFileFromPathAsync(new Uri(path));
        return file is not null && await Launcher.LaunchFileAsync(file);
    }

    private async Task WithOperationAsync(string status, Func<CancellationToken, Task> action)
    {
        if (_working || _lifetime.IsCancellationRequested) return;
        _working = true;
        SourceActions.IsEnabled = SourceSelectionOnly.IsEnabled = false;
        SourceStatus.Text = status;
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            if (!_lifetime.IsCancellationRequested) SourceStatus.Text = error.Message;
        }
        finally
        {
            _working = false;
            SourceActions.IsEnabled = _publication is not null;
            SourceSelectionOnly.IsEnabled = true;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
