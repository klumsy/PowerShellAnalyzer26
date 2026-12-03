using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard
{
    private readonly Dictionary<(PhysicalKey Physical, Key Fallback), Key> _heldRawKeys = [];
    private readonly Dictionary<(PhysicalKey Physical, Key Fallback), HostPromptResponse.Key> _rawReleases = [];
    private readonly HashSet<Key> _rawModifiers = [];
    private readonly Dictionary<KeyBinding, IDisposable> _suppressedRawKeyBindings = [];

    private void SetRawKeyInput(HostRawKeyInput? input)
    {
        ResetRawKeyCapture();
        HostRawKeyInput.IsVisible = input is not null;
        HostRawKeyHint.Text = input is null ? string.Empty :
            $"{(input.NoEcho ? "No echo" : "Echo enabled")}  |  Shift+F5 stops";
        UpdateRawKeyBindings();
    }

    private void ResetRawKeyCapture()
    {
        _rawReleases.Clear();
        _rawModifiers.Clear();
    }

    private void OnRawKeyFocusGained(object? sender, FocusChangedEventArgs e) => UpdateRawKeyBindings();

    private void OnRawKeyFocusLost(object? sender, RoutedEventArgs e)
    {
        ResetRawKeyCapture();
        UpdateRawKeyBindings();
    }

    private void OnRawKeyInputPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_shown?.RawKey is not null && !_submitted)
        {
            HostRawKeyInput.Focus(NavigationMethod.Pointer);
            e.Handled = true;
        }
    }

    private bool IsListeningForRawKey => _shown?.RawKey is not null && !_submitted && HostRawKeyInput.IsFocused;

    private void UpdateRawKeyBindings()
    {
        var listening = IsListeningForRawKey && _keyboardWindow?.IsActive == true;
        bool ShouldSuppress(KeyBinding binding) => binding.Gesture is { } gesture &&
            !IsStopGesture(gesture.Key, gesture.KeyModifiers) &&
            (listening || _heldRawKeys.ContainsValue(gesture.Key));

        // Root gestures run before routed input. Overlay their commands without replacing their bindings.
        foreach (var binding in _suppressedRawKeyBindings.Keys.ToArray())
        {
            if (_keyboardWindow?.KeyBindings.Contains(binding) == true && ShouldSuppress(binding)) continue;
            _suppressedRawKeyBindings[binding].Dispose();
            _suppressedRawKeyBindings.Remove(binding);
        }
        if (_keyboardWindow is not { } window) return;
        foreach (var binding in window.KeyBindings)
        {
            if (_suppressedRawKeyBindings.ContainsKey(binding) || !ShouldSuppress(binding)) continue;
            if (binding.SetValue(KeyBinding.CommandProperty, null!, BindingPriority.Animation) is { } overlay)
                _suppressedRawKeyBindings.Add(binding, overlay);
        }
    }

    internal bool RouteRawKeyDown(KeyEventArgs e, bool beforeEnterTracking = false)
    {
        if (IsStopGesture(e.Key, e.KeyModifiers)) return false;
        var identity = GetRawKeyIdentity(e);
        if (_heldRawKeys.ContainsKey(identity)) return e.Handled = true;
        if (_shown is not { RawKey: { } input } prompt || !IsListeningForRawKey) return false;

        if (e.Key == Key.Enter && (beforeEnterTracking ? _heldEnterKeys.Contains(e.PhysicalKey) : ReferenceEquals(_repeatedEnter, e)))
            return e.Handled = true;
        if (HostPromptKeyboard.IsModifier(e.Key))
        {
            _rawModifiers.Add(e.Key);
            return e.Handled = true;
        }

        if (HostPromptKeyboard.TranslateDown(e, _rawModifiers) is not { } key)
            return e.Handled = true;
        e.Handled = true;
        _heldRawKeys.Add(identity, e.Key);
        if (key.IsControlC && !input.AllowCtrlC) OnStop(HostRawKeyInput, e);
        else if (input.IncludeKeyDown) SubmitRawKey(prompt, key);
        else if (input.IncludeKeyUp) _rawReleases[identity] = key;
        return true;
    }

    private void RouteRawKeyUp(KeyEventArgs e)
    {
        var identity = GetRawKeyIdentity(e);
        var held = _heldRawKeys.Remove(identity);
        _rawModifiers.Remove(e.Key);
        var recorded = _rawReleases.Remove(identity, out var key);
        if (held) e.Handled = true;
        if (held) UpdateRawKeyBindings();
        if (recorded && key is not null && !_submitted && HostRawKeyInput.IsFocused &&
            _shown is { RawKey: { IncludeKeyUp: true } } prompt)
            SubmitRawKey(prompt, key with { KeyDown = false, State = HostPromptKeyboard.ReadState(e, _rawModifiers) });
    }

    private void SubmitRawKey(HostPromptRequest prompt, HostPromptResponse.Key key)
    {
        _submitted = SubmitPrompt?.Invoke(prompt, key) == true;
        UpdatePromptActions();
        UpdateRawKeyBindings();
    }

    private static bool IsStopGesture(Key key, KeyModifiers modifiers) => key == Key.F5 && modifiers == KeyModifiers.Shift;

    private static (PhysicalKey, Key) GetRawKeyIdentity(KeyEventArgs e) =>
        (e.PhysicalKey, e.PhysicalKey == PhysicalKey.None ? e.Key : Key.None);
}
