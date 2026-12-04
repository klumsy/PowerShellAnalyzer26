using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void OnXmlOutlineSelectionChanged(object? sender, SelectionChangedEventArgs e) => SyncElementTransferActions();

    private void SyncElementTransferActions() =>
        XmlCopyElement.IsEnabled = XmlSaveElement.IsEnabled = GetExportElement() is not null;

    private XmlElementSpan? GetExportElement() =>
        _outlineSource is not null && ReferenceEquals(_outlineSource, _shownXml) && (!IsXPathMode || HasCurrentXPathResult()) &&
        XmlOutlineList.SelectedItem is XmlElementSpan { End: var end, Start: var start } element && end > start ? element : null;

    private async void OnXmlCopySourceClick(object? sender, RoutedEventArgs e) =>
        await TransferXmlPreviewAsync(save: false, fromOutline: false);

    private async void OnXmlSaveDocumentClick(object? sender, RoutedEventArgs e) =>
        await TransferXmlPreviewAsync(save: true, fromOutline: false);

    private async void OnXmlCopyElementClick(object? sender, RoutedEventArgs e) =>
        await TransferXmlPreviewAsync(save: false, fromOutline: true);

    private async void OnXmlSaveElementClick(object? sender, RoutedEventArgs e) =>
        await TransferXmlPreviewAsync(save: true, fromOutline: true);

    private Task TransferXmlPreviewAsync(bool save, bool fromOutline)
    {
        if (_trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.Xml } runspace ||
            _shownXml is not { Text.Length: > 0 } preview || !ReferenceEquals(runspace, _shownXmlOwner) ||
            this.FindAncestorOfType<MainWindow>() is not { } window) return Task.CompletedTask;

        var element = fromOutline ? GetExportElement() : null;
        if (fromOutline && element is null) return Task.CompletedTask;
        if (save)
        {
            if (!preview.IsWellFormed) return Task.CompletedTask;
            XmlOutlineButton.Flyout?.Hide();
        }
        return window.TransferCapturedXmlAsync(runspace, preview, element, save,
            fromOutline && !save ? () => ReferenceEquals(GetExportElement(), element) : null);
    }
}
