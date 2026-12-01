using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private OwnedSourceExcerpt? _capturedLineSource;

    private void ShowCapturedLine(OwnedSourceExcerpt source)
    {
        _capturedLineSource = source;
        var range = $"1-{OwnedDebugSource.Document.LineCount}";
        OwnedDebugCapturedLineInput.PlaceholderText = range;
        ToolTip.SetTip(OwnedDebugCapturedLineInput, $"Enter a line from {range}");
        OwnedDebugCapturedLineInput.Text = OwnedDebugSource.GetCapturedCaretPosition()?.Line.ToString(CultureInfo.InvariantCulture);
        OwnedDebugCapturedLinePanel.IsVisible = true;
        OwnedDebugCapturedLineGo.IsEnabled = TryGetCapturedLine(out _);
        OwnedDebugCapturedLineInput.Focus(NavigationMethod.Tab);
        OwnedDebugCapturedLineInput.SelectAll();
    }

    private bool TryGetCapturedLine(out int line) =>
        int.TryParse(OwnedDebugCapturedLineInput.Text, NumberStyles.None, CultureInfo.InvariantCulture, out line) &&
        _capturedLineSource is { } source && ReferenceEquals(source, _debuggerOwner?.SourceExcerpt) &&
        ReferenceEquals(source, OwnedDebugSource.Excerpt) && line >= 1 && line <= OwnedDebugSource.Document.LineCount;

    private void OnCapturedLineTextChanged(object? sender, TextChangedEventArgs e) =>
        OwnedDebugCapturedLineGo.IsEnabled = TryGetCapturedLine(out _);

    private void OnCapturedLineKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            GoToCapturedLine();
        }
    }

    private void OnCapturedLineGoClick(object? sender, RoutedEventArgs e) => GoToCapturedLine();
    private void OnCapturedLineCancelClick(object? sender, RoutedEventArgs e) => CloseCapturedLine(restoreFocus: true);

    private void GoToCapturedLine()
    {
        if (TryGetCapturedLine(out var line))
        {
            CloseCapturedLine(restoreFocus: true);
            OwnedDebugSource.RestoreCapturedCaret(new(line, 1));
        }
    }

    private void CloseCapturedLine(bool restoreFocus)
    {
        if (_capturedLineSource is not { } source)
        {
            return;
        }

        _capturedLineSource = null;
        OwnedDebugCapturedLinePanel.IsVisible = false;
        if (restoreFocus && IsVisible && ReferenceEquals(source, OwnedDebugSource.Excerpt))
        {
            OwnedDebugSource.TextArea.Focus(NavigationMethod.Tab);
        }
    }
}
