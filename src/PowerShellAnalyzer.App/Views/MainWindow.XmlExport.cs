using System.ComponentModel;
using System.Xml;
using Avalonia.Input.Platform;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _xmlTransferActive;

    internal async Task TransferCapturedXmlAsync(RunspaceTabViewModel runspace, XmlPresentationResult preview,
        XmlElementSpan? element, bool save, Func<bool>? isCurrentElement = null)
    {
        if (_xmlTransferActive || DataContext is not MainWindowViewModel owner) return;
        using var lifetime = new CancellationTokenSource();
        if (!IsCurrent()) return;

        _xmlTransferActive = true;
        owner.PropertyChanged += OwnerChanged;
        runspace.PropertyChanged += PreviewChanged;
        DataContextChanged += Retire;
        Closed += Retire;
        try
        {
            var text = element is not null
                ? await Task.Run(() => XmlCaptureExport.ExtractElement(preview, element, lifetime.Token), lifetime.Token)
                : save ? await Task.Run(() => XmlCaptureExport.PrepareDocument(preview, lifetime.Token), lifetime.Token) : preview.Text;
            if (!IsCurrent()) return;
            if (save)
            {
                var path = await _workspacePicker.PickXmlExportPathAsync(this, element is not null);
                if (string.IsNullOrEmpty(path) || !IsCurrent()) return;
                await owner.WriteXmlExportAsync(path, text, lifetime.Token);
                if (IsCurrent()) owner.StatusText = $"Saved {Path.GetFileName(path)}.";
            }
            else if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
                if (IsCurrent()) owner.StatusText = element is null ? "Copied XML source." : $"Copied <{element.Name}> as standalone XML.";
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or
            XmlException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            if (IsCurrent()) owner.StatusText = $"Could not {(save ? "save" : "copy")} XML. {error.Message}";
        }
        finally
        {
            owner.PropertyChanged -= OwnerChanged;
            runspace.PropertyChanged -= PreviewChanged;
            DataContextChanged -= Retire;
            Closed -= Retire;
            _xmlTransferActive = false;
        }

        bool IsCurrent() => !lifetime.IsCancellationRequested && IsVisible && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Xml &&
            ReferenceEquals(runspace.XmlPreview, preview) && isCurrentElement?.Invoke() != false;

        void OwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) lifetime.Cancel();
        }

        void PreviewChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.XmlPreview) or nameof(RunspaceTabViewModel.SelectedWorkspaceTab)) lifetime.Cancel();
        }

        void Retire(object? sender, EventArgs e) => lifetime.Cancel();
    }
}
