using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorCollectionEditorWindow : Window
{
    private readonly bool _isDictionary;
    private readonly bool _hasItemTypes;
    private string StagedMessage => _isDictionary
        ? "Values are staged here. Keys and their order stay fixed."
        : "Values and order are staged here. Nothing changes until you apply.";
    private readonly Func<IReadOnlyList<string?>, CancellationToken, Task<string?>> _apply;
    private readonly ObservableCollection<StagedSlot> _slots;
    private StagedSlot? _editorSlot;
    private CancellationTokenSource? _pendingApply;
    private bool _loadingEditor;
    private bool _movingSlot;
    private bool _closed;

    // A XAML-loaded window has no draft or slots to apply.
    public InspectorCollectionEditorWindow()
        : this(new("Collection", string.Empty, false, []), static (_, _) => Task.FromResult<string?>(null))
    {
    }

    public InspectorCollectionEditorWindow(
        InspectorCollectionEditDraft draft,
        Func<IReadOnlyList<string?>, CancellationToken, Task<string?>> apply)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(apply);
        _isDictionary = draft.Keys is not null;
        _hasItemTypes = draft.ItemTypes is not null;
        _apply = apply;
        var commonType = new InspectorCollectionValueType(draft.ElementTypeName, draft.AllowsNull);
        _slots = new(draft.Items.Select((value, index) => new StagedSlot(index, value,
            draft.ItemTypes?[index] ?? commonType, draft.Keys?[index])));

        InitializeComponent();
        CollectionPropertyName.Text = draft.PropertyName;
        ToolTip.SetTip(CollectionPropertyName, draft.PropertyName);
        CollectionElementType.Text = _hasItemTypes ? "Value types vary by key" :
            $"{(_isDictionary ? "Value" : "Element")} type: {draft.ElementTypeName}";
        ToolTip.SetTip(CollectionElementType, CollectionElementType.Text);
        CollectionSlotCount.Text = $"{_slots.Count.ToString(CultureInfo.InvariantCulture)} {(_slots.Count == 1 ? "slot" : "slots")} / Fixed size";
        CollectionEmptyMessage.IsVisible = _slots.Count == 0;
        CollectionSlots.IsTabStop = _slots.Count > 0;
        if (_isDictionary)
        {
            CollectionSlotCount.Text = $"{_slots.Count} {(_slots.Count == 1 ? "key" : "keys")} / Fixed";
            CollectionSlotHeading.Text = "KEY";
            Grid.SetColumnSpan(CollectionSlotHeading, 2);
            CollectionSourceHeading.IsVisible = CollectionMoveBar.IsVisible = false;
            CollectionShortcuts.Text = "Cmd/Ctrl+Enter apply   Esc cancel";
            CollectionEmptyMessage.Text = "This dictionary has no entries.";
            AutomationProperties.SetHelpText(CollectionSlots, "Use Up and Down to select a fixed key.");
        }

        CollectionValue.TextChanging += (_, _) => StageValue();
        CollectionSetNull.IsCheckedChanged += (_, _) => StageNull();
        CollectionSlots.SelectionChanged += (_, _) =>
        {
            if (!_movingSlot)
            {
                LoadSelection();
            }
        };
        CollectionSlots.ItemsSource = _slots;
        CollectionSlots.SelectedIndex = _slots.Count == 0 ? -1 : 0;
        LoadSelection();
        SetStatus(StagedMessage);

        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && _pendingApply is null)
            {
                FocusSelection();
            }
        }, DispatcherPriority.Input);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // User dismissals wait for Apply; the owner can still retire the draft with Close().
        if (_pendingApply is not null && !e.IsProgrammatic &&
            e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined)
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _pendingApply?.Cancel();
        base.OnClosed(e);
    }

    private void LoadSelection()
    {
        var slot = CollectionSlots.SelectedItem as StagedSlot;
        if (!ReferenceEquals(slot, _editorSlot))
        {
            _editorSlot = slot;
            _loadingEditor = true;
            CollectionValue.Text = slot?.Text ?? string.Empty;
            CollectionSetNull.IsChecked = slot?.IsNull ?? false;
            _loadingEditor = false;
        }

        CollectionSelectedIdentity.Text = slot is null ? string.Empty : slot.HasKey
            ? slot.KeyLabel : $"Slot {slot.PositionLabel} / Source {slot.SourceLabel}";
        ToolTip.SetTip(CollectionSelectedIdentity, slot?.KeyLabel);
        CollectionNoSelection.Text = _slots.Count == 0 ? "No values to edit." : "Select an item to edit its value.";
        CollectionNoSelection.IsVisible = slot is null;
        CollectionValuePane.IsVisible = slot is not null;
        CollectionSetNull.IsVisible = slot is { AllowsNull: true };
        CollectionValueHeading.Text = _hasItemTypes && slot is not null ? $"VALUE / {slot.TypeName.ToUpperInvariant()}" : "VALUE";
        CollectionValueHint.Text = slot switch
        {
            { AllowsNull: true } => "Leave Value blank for an empty string. Use Set to null for no value.",
            { TypeName: "Boolean" } => "Enter true or false.",
            { TypeName: "Char" } => "Enter one character.",
            _ => "Enter a literal value. Numbers use invariant formatting (decimal point: .)."
        };
        AutomationProperties.SetHelpText(CollectionValue, CollectionValueHint.Text);
        UpdateControls();
    }

    private void UpdateControls()
    {
        var editing = _pendingApply is null;
        CollectionEditingArea.IsEnabled = editing;
        CollectionApply.IsEnabled = editing && _slots.Count > 0;
        CollectionCancel.IsEnabled = editing;
        CollectionMoveUp.IsEnabled = _editorSlot is { Position: > 0 };
        CollectionMoveDown.IsEnabled = _editorSlot is { } slot && slot.Position < _slots.Count - 1;
        CollectionSetNull.IsEnabled = _editorSlot is { AllowsNull: true };
        CollectionValue.IsEnabled = _editorSlot is { IsNull: false };
    }

    private void StageValue()
    {
        if (!_loadingEditor && _pendingApply is null && _editorSlot is { IsNull: false } slot)
        {
            slot.SetValue(CollectionValue.Text ?? string.Empty, isNull: false);
            SetStatus(StagedMessage);
        }
    }

    private void StageNull()
    {
        if (!_loadingEditor && _pendingApply is null && _editorSlot is { AllowsNull: true } slot)
        {
            slot.SetValue(slot.Text, CollectionSetNull.IsChecked == true);
            UpdateControls();
            SetStatus(StagedMessage);
        }
    }

    private void OnMoveUpClick(object? sender, RoutedEventArgs e) => MoveSlot(-1);

    private void OnMoveDownClick(object? sender, RoutedEventArgs e) => MoveSlot(1);

    private void MoveSlot(int offset)
    {
        if (_isDictionary || _pendingApply is not null || _editorSlot is not { } slot)
        {
            return;
        }

        var from = slot.Position;
        var to = from + offset;
        if (to < 0 || to >= _slots.Count)
        {
            return;
        }

        var focusList = CollectionSlots.IsKeyboardFocusWithin ||
            (CollectionMoveUp.IsFocused && to == 0) ||
            (CollectionMoveDown.IsFocused && to == _slots.Count - 1);
        _movingSlot = true;
        try
        {
            _slots[to].SetPosition(from);
            slot.SetPosition(to);
            _slots.Move(from, to);
            CollectionSlots.SelectedItem = slot;
        }
        finally
        {
            _movingSlot = false;
        }

        LoadSelection();
        CollectionSlots.ScrollIntoView(to);
        if (focusList)
        {
            FocusSelection();
        }

        SetStatus($"Moved source {slot.SourceLabel} to slot {slot.PositionLabel}. Order is staged.");
    }

    private void FocusSelection()
    {
        if (_editorSlot is null)
        {
            CollectionCancel.Focus(NavigationMethod.Tab);
        }
        else if (CollectionSlots.ContainerFromIndex(_editorSlot.Position)?.Focus(NavigationMethod.Tab) != true)
        {
            CollectionSlots.Focus(NavigationMethod.Tab);
        }
    }

    private async void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Dismiss();
        }
        else if (!_isDictionary && e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            MoveSlot(e.Key == Key.Up ? -1 : 1);
        }
        else if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            e.Handled = true;
            await ApplyAsync();
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Dismiss();

    private void Dismiss()
    {
        if (_pendingApply is null)
        {
            Close();
        }
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e) => await ApplyAsync();

    private async Task ApplyAsync()
    {
        if (_closed || _pendingApply is not null || _slots.Count == 0)
        {
            return;
        }

        var values = Array.AsReadOnly(_slots.Select(slot => slot.IsNull ? null : slot.Text).ToArray());
        using var pending = new CancellationTokenSource();
        _pendingApply = pending;
        UpdateControls();
        SetStatus(_isDictionary ? "Applying staged values..." : "Applying staged values and order...");

        string? error;
        try
        {
            error = await _apply(values, pending.Token);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            error = "Could not apply the staged collection changes.";
        }
        finally
        {
            _pendingApply = null;
        }

        if (_closed)
        {
            return;
        }

        if (error is null)
        {
            Close(true);
            return;
        }

        UpdateControls();
        SetStatus(error, isError: true);
        if (CollectionValue.IsEnabled)
        {
            CollectionValue.Focus(NavigationMethod.Tab);
        }
        else
        {
            CollectionSetNull.Focus(NavigationMethod.Tab);
        }
    }

    private void SetStatus(string text, bool isError = false)
    {
        CollectionStatus.Text = text;
        CollectionStatusBand.Classes.Set("error", isError);
        ToolTip.SetTip(CollectionStatusBand, isError ? text : null);
    }

    private sealed class StagedSlot(int index, string? value, InspectorCollectionValueType type, string? key) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public int Position { get; private set; } = index;
        public string Text { get; private set; } = value ?? string.Empty;
        public bool IsNull { get; private set; } = value is null;
        public string AutomationId { get; } = $"CollectionSourceSlot{index.ToString(CultureInfo.InvariantCulture)}";
        public string SourceLabel { get; } = IndexLabel(index);
        public string PositionLabel => IndexLabel(Position);
        public bool IsArraySlot => key is null;
        public bool HasKey => key is not null;
        public bool AllowsNull => type.AllowsNull;
        public string TypeName => type.Name;
        public string? KeyLabel { get; } = key is null ? null : key.Length == 0 ? "(empty key)" :
            key.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        public string AccessibleName => HasKey ? $"Key {KeyLabel}: {Preview}" :
            $"Slot {PositionLabel}, source {SourceLabel}: {Preview}";

        public string Preview
        {
            get
            {
                if (IsNull)
                {
                    return "(null)";
                }

                if (Text.Length == 0)
                {
                    return AllowsNull ? "(empty string)" : "(blank)";
                }

                var length = Math.Min(Text.Length, 80);
                if (length < Text.Length && char.IsHighSurrogate(Text[length - 1]))
                {
                    length--;
                }

                var preview = Text[..length].Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
                var suffix = length < Text.Length ? "..." : string.Empty;
                return AllowsNull ? $"\"{preview.Replace("\"", "\\\"")}{suffix}\"" : preview + suffix;
            }
        }

        public void SetPosition(int position)
        {
            Position = position;
            PropertyChanged?.Invoke(this, new(nameof(PositionLabel)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleName)));
        }

        public void SetValue(string text, bool isNull)
        {
            Text = text;
            IsNull = isNull;
            PropertyChanged?.Invoke(this, new(nameof(Preview)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleName)));
        }

        private static string IndexLabel(int position) => $"[{position.ToString(CultureInfo.InvariantCulture)}]";
    }
}
