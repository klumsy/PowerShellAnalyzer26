using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private InspectorObjectPickerWindow? _inspectorObjectPicker;

    private void OnInspectorObjectSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.Control } && InspectorTargetPicker.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            _ = ShowInspectorObjectPickerAsync();
        }
    }

    private async void OnFindInspectorObjectClick(object? sender, RoutedEventArgs e)
    {
        if (_inspectorLayoutOwner is { } runspace && ReferenceEquals(runspace, GetCurrentPropertySheetRunspace()))
            await ShowInspectorObjectPickerAsync();
    }

    private async Task ShowInspectorObjectPickerAsync()
    {
        if (_inspectorObjectPicker is not null || DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } owner ||
            TopLevel.GetTopLevel(this) is not MainWindow parent || runspace.InspectorTargets.Count == 0 || !IsCurrent()) return;

        var initial = runspace.SelectedInspectorTarget;
        var captures = runspace.InspectorTargets.Where(target => target.DebuggerScope is null).Select(InspectorObjectChoice.Capture).ToArray();
        if (captures.Length == 0) return;
        var focus = parent.FocusManager?.GetFocusedElement();
        var dialog = _inspectorObjectPicker = new InspectorObjectPickerWindow(captures, initial, runspace.Name);
        var retired = false;
        owner.PropertyChanged += Validate;
        runspace.PropertyChanged += Validate;
        runspace.InspectorTargets.CollectionChanged += InvalidateCollection;
        DataContextChanged += Validate;
        DetachedFromVisualTree += Validate;
        try
        {
            var choice = await dialog.ShowDialog<InspectorObjectChoice?>(parent);
            if (retired || !IsCurrent() || !ReferenceEquals(initial, runspace.SelectedInspectorTarget)) return;
            if (choice is { Target: var target } && ReferenceEquals(runspace.FindInspectorTarget(target.RawValue), target) &&
                target.PickerIdentity == choice.Identity)
                runspace.SelectedInspectorTarget = target;

            if (ReferenceEquals(focus, InspectorTargetPicker))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsCurrent() && _inspectorObjectPicker is null && parent.FocusManager?.GetFocusedElement() is null)
                        InspectorTargetPicker.Focus(NavigationMethod.Tab);
                }, DispatcherPriority.Input);
            }
        }
        finally
        {
            owner.PropertyChanged -= Validate;
            runspace.PropertyChanged -= Validate;
            runspace.InspectorTargets.CollectionChanged -= InvalidateCollection;
            DataContextChanged -= Validate;
            DetachedFromVisualTree -= Validate;
            _inspectorObjectPicker = null;
        }

        bool IsCurrent() => ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedRunspace, runspace) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), parent) && InspectorTargetPicker.IsEffectivelyVisible && !HasActiveInspectorEdit &&
            !runspace.IsRetired && !runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop is null;

        void Validate(object? sender, EventArgs e)
        {
            if (dialog.IsVisible && (!IsCurrent() || !ReferenceEquals(initial, runspace.SelectedInspectorTarget))) Retire();
        }

        void InvalidateCollection(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add) Retire();
        }

        void Retire()
        {
            retired = true;
            if (dialog.IsVisible) dialog.Close(null);
        }
    }
}
