using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private int _breakpointMenuRequest;

    private void WireBreakpointMenu()
    {
        Editor.TextArea.ContextRequested += OnEditorContextRequested;
        Editor.TextArea.AddHandler(KeyUpEvent, OnEditorContextKeyUp, RoutingStrategies.Tunnel);
        Editor.TextArea.AddHandler(KeyDownEvent, CancelPendingBreakpointMenu, RoutingStrategies.Tunnel);
        Editor.TextArea.AddHandler(PointerPressedEvent, CancelPendingBreakpointMenu, RoutingStrategies.Tunnel);
    }

    private void CancelPendingBreakpointMenu(object? sender, RoutedEventArgs e) => _breakpointMenuRequest++;

    private void OnEditorContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var textView = Editor.TextArea.TextView;
        if (!e.TryGetPosition(textView, out var point))
        {
            e.Handled = TryRequestBreakpointMenu(Editor.CaretOffset, pointer: null);
        }
        else if (textView.VisualLinesValid && new Rect(textView.Bounds.Size).Contains(point) &&
            textView.GetPositionFloor(point + textView.ScrollOffset) is { } position)
        {
            e.Handled = TryRequestBreakpointMenu(Editor.Document.GetOffset(position.Location), point);
        }
    }

    private void OnEditorContextKeyUp(object? sender, KeyEventArgs e)
    {
        if ((e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift) ||
            (e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None))
        {
            e.Handled = TryRequestBreakpointMenu(Editor.CaretOffset, pointer: null);
        }
    }

    private bool TryRequestBreakpointMenu(int offset, Point? pointer)
    {
        var request = ++_breakpointMenuRequest;
        var textView = Editor.TextArea.TextView;
        if (HasExistingContextActions() ||
            DataContext is not DocumentTabViewModel document ||
            this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } owner ||
            !ReferenceEquals(document, owner.SelectedDocument) || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return false;
        }

        var text = Editor.Text;
        var version = Editor.Document.Version;
        var caret = Editor.CaretOffset;
        var scrollOffset = textView.ScrollOffset;
        var focused = topLevel.FocusManager?.GetFocusedElement();
        var anchor = pointer ??
            (textView.GetVisualPosition(Editor.TextArea.Caret.Position, VisualYPosition.TextBottom) - scrollOffset);
        _ = ResolveAndOpenAsync();
        return true;

        async Task ResolveAndOpenAsync()
        {
            var target = await Task.Run(() => EditorBreakpointTarget.Resolve(text, offset, atCaret: pointer is null));
            if (target is null || request != _breakpointMenuRequest || !ReferenceEquals(version, Editor.Document.Version) ||
                !ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)) || !IsEffectivelyVisible || !IsCurrentContext() ||
                !ReferenceEquals(focused, topLevel.FocusManager?.GetFocusedElement()) || caret != Editor.CaretOffset ||
                scrollOffset != textView.ScrollOffset || HasExistingContextActions())
            {
                return;
            }

            var item = new MenuItem
            {
                Header = target.Kind == BreakpointKind.Command ? "Break on Command" : "Break on Variable Write"
            };
            item.Click += async (_, _) =>
            {
                if (IsCurrentContext() && ReferenceEquals(version, Editor.Document.Version))
                {
                    await owner.AddEditorBreakpointAsync(target.Kind, target.Target);
                }
            };

            var menu = new ContextMenu
            {
                Items = { item },
                Placement = PlacementMode.BottomEdgeAlignedLeft,
                PlacementRect = new Rect(Math.Clamp(anchor.X, 0, textView.Bounds.Width),
                    Math.Clamp(anchor.Y, 0, textView.Bounds.Height), 0, 0)
            };
            if (target.Kind == BreakpointKind.Command && CanRequestDotSourcedDefinition(owner, document))
            {
                var definition = new MenuItem
                {
                    Header = "Go to Dot-Sourced Definition",
                    InputGesture = new KeyGesture(Key.F12, KeyModifiers.Alt)
                };
                definition.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (IsCurrentContext() && ReferenceEquals(version, Editor.Document.Version) && Editor.CaretOffset == caret)
                    {
                        _ = GoToDotSourcedDefinitionAsync(offset);
                    }
                }, DispatcherPriority.Input);
                menu.Items.Add(definition);
            }
            menu.Closed += (_, _) => textView.ClearValue(ContextMenuProperty);
            textView.ContextMenu = menu;
            menu.Open(textView);
        }

        bool IsCurrentContext() => ReferenceEquals(DataContext, document) &&
            ReferenceEquals(document, owner.SelectedDocument) && ReferenceEquals(runspace, owner.SelectedRunspace);

        bool HasExistingContextActions() =>
            HasMenu(textView) || HasMenu(Editor.TextArea) || HasMenu(Editor);

        static bool HasMenu(Control control) => control.ContextMenu is not null || control.ContextFlyout is not null;
    }
}
