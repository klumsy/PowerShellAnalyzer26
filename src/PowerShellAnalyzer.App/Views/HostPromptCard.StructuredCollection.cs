using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard
{
    private enum CollectionAdvance { NotHandled, Moved, Leave }

    private sealed class CollectionEntry
    {
        private const string ItemPrefix = "HostPromptFieldItem";
        private readonly HostPromptFieldKind _kind;
        private readonly string _label;
        private readonly string _suffix;
        private readonly string? _help;
        private readonly Action _updateActions;
        private readonly List<ItemRow> _items = [];
        private readonly StackPanel _rows = new() { Spacing = 3 };
        private readonly Button _add;
        private readonly TextBlock _count = new()
        {
            FontSize = 10.5, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center
        };
        private int _nextItemId;
        private StructuredValueEntry? _firstInvalid;

        public CollectionEntry(HostPromptFieldKind kind, string label, string suffix, string? help, Action updateActions)
        {
            _kind = kind;
            _label = label;
            _suffix = suffix;
            _help = help;
            _updateActions = updateActions;
            _add = CreateListButton("+ Add item", $"HostPromptFieldAdd{suffix}", $"Add item to {label}",
                $"No items submits an empty list. Add up to {HostPromptRequest.MaximumCollectionItems} items.");
            _add.Click += (_, _) => AddItem();
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _add, _count } };
            Panel = new StackPanel { Spacing = 3, Children = { _rows, tools } };
            UpdateItemCount();
        }

        public StackPanel Panel { get; }
        public Control FirstControl => _items.Count == 0 ? _add : _items[0].Editor.FirstControl;
        public Control? UnansweredControl => _items.Select(item => item.Editor.UnansweredControl)
            .FirstOrDefault(control => control is not null);

        public void SetInputMode(bool usesInput, Control? mode)
        {
            if (!usesInput)
            {
                Clear(mode);
            }
            Panel.IsVisible = usesInput;
        }

        private void AddItem()
        {
            if (_items.Count >= HostPromptRequest.MaximumCollectionItems)
            {
                return;
            }

            // An ID belongs to the item until removal, not to its current position in the list.
            var itemId = (_nextItemId++).ToString(CultureInfo.InvariantCulture);
            var suffix = $"{_suffix}_{itemId}";
            var editor = CreateStructuredValueEntry(_kind, ItemLabel(_items.Count), ItemPrefix, suffix, _help, required: true);
            var remove = CreateListButton("Remove", $"{ItemPrefix}Remove{suffix}", $"Remove {ItemLabel(_items.Count)}",
                "Remove this item from the list.");
            var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
            Grid.SetColumn(remove, 1);
            remove.VerticalAlignment = VerticalAlignment.Top;
            panel.Children.Add(editor.Editor);
            panel.Children.Add(remove);
            var item = new ItemRow(editor, remove, panel);
            remove.Click += (_, _) => RemoveItem(item);
            if (editor.BooleanChoice is { } choice)
            {
                choice.SelectionChanged += (_, _) => _updateActions();
            }
            _items.Add(item);
            _rows.Children.Add(panel);
            // Move off Add before disabling it at the limit.
            FocusItemControl(editor.FirstControl);
            UpdateItemCount();
            _updateActions();
        }

        private void RemoveItem(ItemRow item)
        {
            var index = _items.IndexOf(item);
            if (index < 0)
            {
                return;
            }
            _items.RemoveAt(index);
            if (ReferenceEquals(_firstInvalid, item.Editor))
            {
                _firstInvalid = null;
            }
            UpdateItemCount();
            FocusItemControl(index < _items.Count ? _items[index].Editor.FirstControl : _add);
            item.Editor.ClearDraft();
            _rows.Children.Remove(item.Panel);
            for (; index < _items.Count; index++)
            {
                var remaining = _items[index];
                var label = ItemLabel(index);
                AutomationProperties.SetName(remaining.Remove, $"Remove {label}");
                if (remaining.Editor.Credential is { } credential)
                {
                    AutomationProperties.SetName(credential.UserName, $"{label} user name");
                    AutomationProperties.SetName(credential.Password, $"{label} password");
                }
                else
                {
                    AutomationProperties.SetName(remaining.Editor.FirstControl, label);
                }
            }
            _updateActions();
        }

        public CollectionAdvance AdvanceInput()
        {
            for (var index = 0; index < _items.Count; index++)
            {
                var editor = _items[index].Editor;
                if (editor.AdvanceCredential())
                {
                    return CollectionAdvance.Moved;
                }
                if (!editor.IsTextEndFocused)
                {
                    continue;
                }
                if (index + 1 < _items.Count)
                {
                    FocusItemControl(_items[index + 1].Editor.FirstControl);
                    return CollectionAdvance.Moved;
                }
                if (_add.IsEnabled)
                {
                    FocusItemControl(_add);
                    return CollectionAdvance.Moved;
                }
                return CollectionAdvance.Leave;
            }
            return CollectionAdvance.NotHandled;
        }

        public bool Validate()
        {
            _firstInvalid = null;
            foreach (var item in _items)
            {
                if (!item.Editor.Validate(true))
                {
                    _firstInvalid ??= item.Editor;
                }
            }
            return _firstInvalid is null;
        }

        public void FocusError() => _firstInvalid?.FocusError();

        public HostPromptFieldValue.Items ReadValue()
        {
            var values = new HostPromptFieldValue[_items.Count];
            try
            {
                for (var index = 0; index < values.Length; index++)
                {
                    values[index] = _items[index].Editor.ReadValue();
                }
                return new HostPromptFieldValue.Items(values);
            }
            catch
            {
                foreach (var value in values)
                {
                    DisposeStructuredValue(value);
                }
                throw;
            }
        }

        public void ClearSecrets()
        {
            foreach (var item in _items)
            {
                item.Editor.ClearSecret();
            }
        }

        public void Clear(Control? mode = null)
        {
            if (_rows.IsKeyboardFocusWithin)
            {
                _add.IsEnabled = true;
                (mode ?? _add).Focus();
            }
            foreach (var item in _items)
            {
                item.Editor.ClearDraft();
            }
            _items.Clear();
            _rows.Children.Clear();
            _nextItemId = 0;
            _firstInvalid = null;
            UpdateItemCount();
        }

        private string ItemLabel(int index) => $"{_label} item {index + 1}";

        private void UpdateItemCount()
        {
            _add.IsEnabled = _items.Count < HostPromptRequest.MaximumCollectionItems;
            _count.Text = _items.Count switch { 0 => "No items", 1 => "1 item", _ => $"{_items.Count} items" };
        }

        private static Button CreateListButton(string content, string id, string name, string help)
        {
            var button = new Button { Content = content, Padding = new Thickness(5, 1), FontSize = 11 };
            button.Classes.Add("workbench");
            button.Classes.Add("toolbar");
            SetFieldAutomation(button, id, name, help, required: false);
            ToolTip.SetTip(button, WrappedTip(help));
            return button;
        }

        private static void FocusItemControl(Control control)
        {
            control.Focus(NavigationMethod.Tab);
            // A just-added row may not have been arranged when focus requested scrolling.
            Dispatcher.UIThread.Post(() =>
            {
                if (control.IsFocused)
                {
                    control.BringIntoView();
                }
            }, DispatcherPriority.Loaded);
        }

        private sealed record ItemRow(StructuredValueEntry Editor, Button Remove, Grid Panel);
    }
}
