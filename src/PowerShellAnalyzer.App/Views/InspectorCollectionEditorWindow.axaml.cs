using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorCollectionEditorWindow : Window
{
    private readonly bool _isDictionary;
    private readonly bool _hasItemTypes;
    private readonly InspectorCollectionValueType _commonType;
    private readonly IReadOnlyList<InspectorCollectionValueType> _newItemTypes;
    private readonly int _maximumItems;
    private int _nextSlotId;
    private string StagedMessage => _isDictionary
        ? "Keys and values are staged. Nothing changes until you apply."
        : "Values and slots are staged. Nothing changes until you apply.";
    private readonly Func<InspectorCollectionEditSubmission, CancellationToken, Task<string?>> _apply;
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
        Func<InspectorCollectionEditSubmission, CancellationToken, Task<string?>> apply,
        string? contextLabel = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(apply);
        _isDictionary = draft.Keys is not null;
        _hasItemTypes = draft.ItemTypes is not null;
        _apply = apply;
        _commonType = new(draft.ElementTypeName, draft.AllowsNull);
        _newItemTypes = draft.NewItemTypes;
        _maximumItems = draft.MaximumItems;
        _nextSlotId = draft.Items.Count;
        _slots = new(draft.Items.Select((value, index) => new StagedSlot(index, index, index, value,
            draft.ItemTypes?[index] ?? _commonType, draft.Keys?[index], draft.RetainedItems?.GetValueOrDefault(index))));

        InitializeComponent();
        if (draft.RetainedItems is { Count: > 0 }) Height = 455;
        if (contextLabel is not null) CollectionContextLabel.Text = contextLabel;
        CollectionPropertyName.Text = draft.PropertyName;
        ToolTip.SetTip(CollectionPropertyName, draft.PropertyName);
        CollectionElementType.Text = _hasItemTypes ? (_isDictionary ? "Value types vary by key" : "Value types vary by slot") :
            $"{(_isDictionary ? "Value" : "Element")} type: {draft.ElementTypeName}";
        if (draft.ContainerTypeName is { } listType) CollectionElementType.Text = $"{listType} | {CollectionElementType.Text}";
        ToolTip.SetTip(CollectionElementType, CollectionElementType.Text);
        ToolTip.SetTip(CollectionSlotCount, $"At most {_maximumItems} items can be staged.");
        if (_isDictionary)
        {
            CollectionSlotHeading.Text = "KEY";
            Grid.SetColumnSpan(CollectionSlotHeading, 2);
            CollectionSourceHeading.IsVisible = CollectionMoveUp.IsVisible = CollectionMoveDown.IsVisible = false;
            CollectionKeyPane.IsVisible = true;
            CollectionAddItem.Content = "Add Key";
            CollectionRemoveItem.Content = "Remove Key";
            AutomationProperties.SetName(CollectionAddItem, "Add key");
            AutomationProperties.SetName(CollectionRemoveItem, "Remove selected key");
            CollectionShortcuts.Text = "Cmd/Ctrl+Enter apply   Esc cancel";
            CollectionEmptyMessage.Text = "This dictionary has no entries.";
            AutomationProperties.SetHelpText(CollectionSlots, "Use Up and Down to select a key. Add or remove keys before applying.");
        }
        CollectionNewValueType.ItemsSource = _newItemTypes;

        CollectionValue.TextChanging += (_, _) => StageValue();
        CollectionKey.TextChanging += (_, _) => StageKey();
        CollectionNewValueType.SelectionChanged += (_, _) => StageValueType();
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
            CollectionKey.Text = slot?.Key ?? string.Empty;
            CollectionNewValueType.SelectedItem = slot is { SourceIndex: null } ? slot.Type : null;
            _loadingEditor = false;
            SetRetainedPreview(slot?.Retained);
        }

        UpdateSelectionLabel(slot);
        CollectionNoSelection.Text = _slots.Count == 0 ? "Add an item to stage a value." : "Select an item to edit its value.";
        CollectionNoSelection.IsVisible = slot is null;
        CollectionValuePane.IsVisible = slot is not null;
        CollectionNewTypePane.IsVisible = _hasItemTypes && slot is { SourceIndex: null };
        CollectionSetNull.IsVisible = slot is { AllowsNull: true, Retained: null };
        CollectionValue.IsVisible = slot is { Retained: null };
        CollectionRetainedPane.IsVisible = slot?.Retained is not null;
        CollectionValueHeading.Text = slot is { Retained: not null } ? "STORED MEMBERS" :
            _hasItemTypes && slot is not null ? $"VALUE / {slot.TypeName.ToUpperInvariant()}" : "VALUE";
        CollectionValueHint.Text = slot switch
        {
            { Retained: not null } => _isDictionary
                ? "Read-only members. Rename or remove the key without editing its object."
                : "Read-only members. You can move or remove the original object.",
            { AllowsNull: true } => "Leave Value blank for an empty string. Use Set to null for no value.",
            { TypeName: "Boolean" } => "Enter true or false.",
            { TypeName: "Char" } => "Enter one character.",
            _ => "Enter a literal value. Numbers use invariant formatting (decimal point: .)."
        };
        AutomationProperties.SetHelpText(CollectionValue, CollectionValueHint.Text);
        UpdateControls();
    }

    private void SetRetainedPreview(ResultSnapshotNode? retained)
    {
        if (retained is null)
        {
            CollectionRetainedMembers.Source = null;
            return;
        }
        var root = retained with { Name = "Object" };
        var source = new HierarchicalTreeDataGridSource<ResultSnapshotNode>([root]);
        source.Columns.Add(new HierarchicalExpanderColumn<ResultSnapshotNode>(
            new TextColumn<ResultSnapshotNode, string>("Member", row => row.Name, width: new GridLength(1, GridUnitType.Star),
                options: new TextColumnOptions<ResultSnapshotNode> { MinWidth = new GridLength(106) }),
            row => row.Children));
        source.Columns.Add(new TextColumn<ResultSnapshotNode, string>("Value", row => row.Text, width: new GridLength(1.2, GridUnitType.Star),
            options: new TextColumnOptions<ResultSnapshotNode> { MinWidth = new GridLength(132) }));
        CollectionRetainedMembers.Source = source;
        if (root.Children.Count != 0) source.Expand(0);
    }

    private void UpdateSelectionLabel(StagedSlot? slot)
    {
        CollectionSelectedIdentity.Text = slot is null ? string.Empty : slot.HasKey
            ? slot.KeyLabel : $"Slot {slot.PositionLabel} / {(slot.SourceIndex is null ? "New item" : $"Source {slot.SourceLabel}")}";
        ToolTip.SetTip(CollectionSelectedIdentity, slot?.KeyLabel);
    }

    private void UpdateControls()
    {
        var editing = _pendingApply is null;
        CollectionEditingArea.IsEnabled = editing;
        CollectionApply.IsEnabled = editing;
        CollectionCancel.IsEnabled = editing;
        CollectionAddItem.IsEnabled = editing && _slots.Count < _maximumItems;
        CollectionRemoveItem.IsEnabled = editing && _editorSlot is not null;
        CollectionEmptyMessage.IsVisible = _slots.Count == 0;
        CollectionSlots.IsTabStop = _slots.Count > 0;
        var unit = _isDictionary ? "key" : "slot";
        CollectionSlotCount.Text = $"{_slots.Count.ToString(CultureInfo.InvariantCulture)} {unit}{(_slots.Count == 1 ? string.Empty : "s")}";
        CollectionMoveUp.IsEnabled = _editorSlot is { Position: > 0 };
        CollectionMoveDown.IsEnabled = _editorSlot is { } slot && slot.Position < _slots.Count - 1;
        CollectionSetNull.IsEnabled = _editorSlot is { AllowsNull: true };
        CollectionValue.IsEnabled = _editorSlot is { IsNull: false, Retained: null };
    }

    private void StageKey()
    {
        if (!_loadingEditor && _pendingApply is null && _editorSlot is { HasKey: true } slot)
        {
            slot.SetKey(CollectionKey.Text ?? string.Empty);
            UpdateSelectionLabel(slot);
            SetStatus(StagedMessage);
        }
    }

    private void StageValueType()
    {
        if (!_loadingEditor && _pendingApply is null && _editorSlot is { SourceIndex: null } slot &&
            CollectionNewValueType.SelectedItem is InspectorCollectionValueType type)
        {
            slot.Type = type;
            slot.SetValue(slot.Text, isNull: slot.IsNull && type.AllowsNull);
            _loadingEditor = true;
            CollectionSetNull.IsChecked = slot.IsNull;
            _loadingEditor = false;
            LoadSelection();
            SetStatus(StagedMessage);
        }
    }

    private void OnAddItemClick(object? sender, RoutedEventArgs e)
    {
        if (_pendingApply is not null || _slots.Count >= _maximumItems)
        {
            return;
        }

        var slot = new StagedSlot(_slots.Count, _nextSlotId++, sourceIndex: null, value: string.Empty,
            _newItemTypes.FirstOrDefault() ?? _commonType, key: _isDictionary ? string.Empty : null);
        _slots.Add(slot);
        CollectionSlots.SelectedItem = slot;
        CollectionSlots.ScrollIntoView(slot);
        (_isDictionary ? CollectionKey : CollectionValue).Focus(NavigationMethod.Tab);
        SetStatus(StagedMessage);
    }

    private void OnRemoveItemClick(object? sender, RoutedEventArgs e)
    {
        if (_pendingApply is not null || _editorSlot is not { } slot)
        {
            return;
        }

        var index = slot.Position;
        _movingSlot = true;
        try
        {
            _slots.RemoveAt(index);
            for (var i = index; i < _slots.Count; i++)
            {
                _slots[i].SetPosition(i);
            }
            CollectionSlots.SelectedIndex = Math.Min(index, _slots.Count - 1);
        }
        finally
        {
            _movingSlot = false;
        }
        LoadSelection();
        FocusSelection();
        SetStatus(StagedMessage);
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
            (CollectionAddItem.IsEnabled ? CollectionAddItem : CollectionCancel).Focus(NavigationMethod.Tab);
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
        if (_closed || _pendingApply is not null)
        {
            return;
        }

        var submission = _isDictionary
            ? new InspectorCollectionEditSubmission([], Array.AsReadOnly(_slots.Select(slot => new InspectorDictionaryEntryEdit(
                slot.Key!, slot.IsNull ? null : slot.Text, slot.SourceIndex, slot.SourceIndex is null && _hasItemTypes ? slot.TypeName : null,
                KeepOriginal: slot.Retained is not null)).ToArray()))
            : _hasItemTypes
                ? new InspectorCollectionEditSubmission([], MixedArrayEntries: Array.AsReadOnly(_slots.Select(slot =>
                    new InspectorArrayEntryEdit(slot.IsNull ? null : slot.Text, slot.SourceIndex,
                        slot.SourceIndex is null ? slot.TypeName : null, KeepOriginal: slot.Retained is not null)).ToArray()))
                : new InspectorCollectionEditSubmission(Array.AsReadOnly(_slots.Select(slot => slot.IsNull ? null : slot.Text).ToArray()));
        using var pending = new CancellationTokenSource();
        _pendingApply = pending;
        UpdateControls();
        SetStatus(_isDictionary ? "Applying staged keys and values..." : "Applying staged values and order...");

        string? error;
        try
        {
            error = await _apply(submission, pending.Token);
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
        if (_editorSlot is null)
        {
            FocusSelection();
        }
        else if (_isDictionary && error.StartsWith("Key ", StringComparison.Ordinal))
        {
            CollectionKey.Focus(NavigationMethod.Tab);
        }
        else if (CollectionValue.IsEnabled)
        {
            CollectionValue.Focus(NavigationMethod.Tab);
        }
        else if (_editorSlot.Retained is not null)
        {
            FocusSelection();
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

    private sealed class StagedSlot(int index, int id, int? sourceIndex, string? value, InspectorCollectionValueType type, string? key,
        ResultSnapshotNode? retained = null) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public int Position { get; private set; } = index;
        public string Text { get; private set; } = value ?? string.Empty;
        public bool IsNull { get; private set; } = value is null;
        public int? SourceIndex { get; } = sourceIndex;
        public string AutomationId { get; } = $"CollectionSourceSlot{id.ToString(CultureInfo.InvariantCulture)}";
        public string SourceLabel { get; } = sourceIndex is int source ? IndexLabel(source) : "New";
        public string PositionLabel => IndexLabel(Position);
        public string? Key { get; private set; } = key;
        public bool IsArraySlot => Key is null;
        public bool HasKey => !IsArraySlot;
        public ResultSnapshotNode? Retained { get; } = retained;
        public InspectorCollectionValueType Type { get; set; } = type;
        public bool AllowsNull => Type.AllowsNull;
        public string TypeName => Type.Name;
        public string? KeyLabel => Key is not { } current ? null : current.Length == 0 ? "(empty key)" :
            current.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        public string AccessibleName => HasKey ? $"Key {KeyLabel}: {Preview}" :
            $"Slot {PositionLabel}, source {SourceLabel}: {Preview}";

        public string Preview
        {
            get
            {
                if (Retained is { } captured)
                {
                    return $"{captured.TypeName} (keep)";
                }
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

        public void SetKey(string key)
        {
            Key = key;
            PropertyChanged?.Invoke(this, new(nameof(KeyLabel)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleName)));
        }

        private static string IndexLabel(int position) => $"[{position.ToString(CultureInfo.InvariantCulture)}]";
    }
}
