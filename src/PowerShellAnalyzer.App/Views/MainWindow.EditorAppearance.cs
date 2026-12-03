using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private EditorAppearanceWindow? _editorAppearanceWindow;

    private async void OnEditorAppearanceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { EditorAppearanceLoaded: true } owner || !IsVisible) return;
        if (_editorAppearanceWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var focus = FocusManager?.GetFocusedElement();
        var initial = owner.EditorAppearance;
        var window = new EditorAppearanceWindow(initial);
        _editorAppearanceWindow = window;
        var appearance = await window.ShowDialog<EditorAppearance?>(this);
        if (!ReferenceEquals(_editorAppearanceWindow, window)) return;
        _editorAppearanceWindow = null;
        if (!ReferenceEquals(DataContext, owner) || !IsVisible) return;
        if (appearance is not null && ReferenceEquals(initial, owner.EditorAppearance)) owner.ApplyEditorAppearance(appearance);
        Dispatcher.UIThread.Post(() =>
        {
            if (_editorAppearanceWindow is null && focus is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control &&
                GetTopLevel(control) == this) control.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void CloseEditorAppearance()
    {
        var window = _editorAppearanceWindow;
        _editorAppearanceWindow = null;
        window?.Close();
    }
}
