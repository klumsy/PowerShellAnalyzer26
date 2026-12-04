using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private int _editorMenuRequest;
    private bool _editorMenuChordDown;

    private void WireEditorMenu()
    {
        Editor.TextArea.ContextRequested += OnEditorContextRequested;
        Editor.TextArea.AddHandler(KeyDownEvent, OnEditorContextKeyDown, RoutingStrategies.Tunnel);
        Editor.TextArea.AddHandler(KeyUpEvent, OnEditorContextKeyUp, RoutingStrategies.Tunnel);
        Editor.TextArea.AddHandler(PointerPressedEvent, CancelPendingEditorMenu, RoutingStrategies.Tunnel);
    }

    private void CancelPendingEditorMenu(object? sender, RoutedEventArgs e) => _editorMenuRequest++;

    private void OnEditorContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var textView = Editor.TextArea.TextView;
        if (!e.TryGetPosition(textView, out var point))
        {
            e.Handled = TryRequestEditorMenu(Editor.CaretOffset, pointer: null);
        }
        else if (textView.VisualLinesValid && new Rect(textView.Bounds.Size).Contains(point) &&
            textView.GetPositionFloor(point + textView.ScrollOffset) is { } position)
        {
            e.Handled = TryRequestEditorMenu(Editor.Document.GetOffset(position.Location), point);
        }
    }

    private void OnEditorContextKeyDown(object? sender, KeyEventArgs e)
    {
        CancelPendingEditorMenu(sender, e);
        if (e.Key != Key.F10) return;
        // The Menu key uses Avalonia's ContextRequested on release. Shift+F10 must
        // use the modifiers on press, since Shift can be released first.
        _editorMenuChordDown = e.KeyModifiers == KeyModifiers.Shift &&
            TryRequestEditorMenu(Editor.CaretOffset, pointer: null);
        e.Handled = _editorMenuChordDown;
    }

    private void OnEditorContextKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F10 || !_editorMenuChordDown) return;
        _editorMenuChordDown = false;
        e.Handled = true;
    }

    private bool TryRequestEditorMenu(int offset, Point? pointer)
    {
        var request = ++_editorMenuRequest;
        var textView = Editor.TextArea.TextView;
        if (HasExistingContextActions() ||
            DataContext is not DocumentTabViewModel document ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel { SelectedRunspace: { } runspace } owner } window ||
            !ReferenceEquals(document, owner.SelectedDocument) || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return false;
        }

        var text = Editor.Text;
        var version = Editor.Document.Version;
        var sourcePathRevision = document.SourcePathRevision;
        var source = new WorkspaceSource(document.SourcePath, document.Title, text, null);
        var caret = Editor.CaretOffset;
        var selectionStart = Editor.SelectionStart;
        var selectionLength = Editor.SelectionLength;
        var selection = selectionLength > 0 && (pointer is null || offset >= selectionStart && offset < selectionStart + selectionLength)
            ? Editor.SelectedText : null;
        var watch = owner.CaptureEditorWatch(document, selection, offset, atCaret: pointer is null);
        var canResolveCommands = !runspace.IsBusy && !runspace.IsDebuggerStopped;
        var scrollOffset = textView.ScrollOffset;
        var focused = topLevel.FocusManager?.GetFocusedElement();
        _ = ResolveAndOpenAsync();
        return true;

        async Task ResolveAndOpenAsync()
        {
            var target = await Task.Run(() => EditorBreakpointTarget.Resolve(text, offset, atCaret: pointer is null));
            // A variable inside an expandable string is a language action target
            // even when it is not eligible for the breakpoint menu item.
            var variable = target?.Kind != BreakpointKind.Command
                ? await PowerShellScriptParseService.GetSourceVariableNavigationAsync(source, offset)
                : null;
            var hasVariableActions = target?.Kind == BreakpointKind.Variable || variable?.Definition is not null;
            var parameter = canResolveCommands && target is null && variable is not { IsVariable: true }
                ? await PowerShellScriptParseService.GetSourceParameterUseAsync(text, offset) : null;
            var atParameterDeclaration = canResolveCommands && variable is { IsVariable: true } &&
                await PowerShellScriptParseService.IsSourceParameterDeclarationAsync(text, offset);
            if (request != _editorMenuRequest || !ReferenceEquals(version, Editor.Document.Version) ||
                !ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)) || !IsEffectivelyVisible || !IsCurrentContext() ||
                !ReferenceEquals(focused, topLevel.FocusManager?.GetFocusedElement()) || caret != Editor.CaretOffset ||
                selectionStart != Editor.SelectionStart || selectionLength != Editor.SelectionLength ||
                pointer is not null && scrollOffset != textView.ScrollOffset || HasExistingContextActions())
            {
                return;
            }

            var anchor = pointer ??
                (textView.GetVisualPosition(Editor.TextArea.Caret.Position, VisualYPosition.TextBottom) - textView.ScrollOffset);
            var menu = new ContextMenu
            {
                Placement = PlacementMode.AnchorAndGravity,
                PlacementAnchor = PopupAnchor.BottomLeft,
                PlacementGravity = PopupGravity.BottomRight,
                PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY |
                    PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.SlideY,
                PlacementRect = new Rect(Math.Clamp(anchor.X, 0, textView.Bounds.Width),
                    Math.Clamp(anchor.Y, 0, textView.Bounds.Height), 1, 1)
            };
            if (watch is not null && CanAddWatch(watch))
            {
                var addWatch = new MenuItem { Header = "Add to Watch" };
                addWatch.Click += (_, _) =>
                {
                    if (addWatch.IsEnabled && CanAddWatch(watch) && owner.AddEditorWatch(watch) is { } entry)
                    {
                        window.ShowEditorWatch(owner, watch, entry);
                    }
                };
                menu.Items.Add(addWatch);
                MenuItem? editorPin = null;
                if (owner.CanPinEditorWatch(watch))
                {
                    editorPin = new MenuItem
                    {
                        Header = owner.IsEditorWatchPinned(watch) ? "Remove Editor Pin" : "Pin Watch in Editor"
                    };
                    editorPin.Click += (_, _) =>
                    {
                        if (editorPin.IsEnabled && CanAddWatch(watch))
                        {
                            owner.ToggleEditorWatchPin(watch);
                        }
                    };
                    menu.Items.Add(editorPin);
                }
                owner.DebuggerDataTipsInvalidated += DisableWatch;
                Editor.TextChanged += DisableWatch;
                menu.Closed += (_, _) =>
                {
                    owner.DebuggerDataTipsInvalidated -= DisableWatch;
                    Editor.TextChanged -= DisableWatch;
                };

                void DisableWatch(object? sender, EventArgs args)
                {
                    addWatch.IsEnabled = false;
                    if (editorPin is not null)
                    {
                        editorPin.IsEnabled = false;
                    }
                }
            }
            if (target is not null)
            {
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
                menu.Items.Add(item);
            }
            if (hasVariableActions ||
                (target?.Kind == BreakpointKind.Command || parameter is not null) &&
                runspace is { IsBusy: false, IsDebuggerStopped: false })
            {
                var definition = new MenuItem
                {
                    Header = "Go to Definition",
                    InputGesture = new KeyGesture(Key.F12, KeyModifiers.Alt)
                };
                definition.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (CanUseTarget())
                    {
                        _ = GoToDefinitionAsync(offset);
                    }
                }, DispatcherPriority.Input);
                menu.Items.Add(definition);
            }
            if (variable?.Definition is not null || parameter is not null)
            {
                var references = new MenuItem
                {
                    Header = "Find References",
                    InputGesture = new KeyGesture(Key.F12, KeyModifiers.Shift)
                };
                references.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (CanUseTarget()) _ = window.ShowWorkspaceReferencesAsync(offset);
                }, DispatcherPriority.Input);
                menu.Items.Add(references);
            }
            if (atParameterDeclaration)
            {
                var callSites = new MenuItem { Header = "Find Parameter Call Sites" };
                callSites.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (CanUseTarget()) _ = window.ShowWorkspaceReferencesAsync(offset, parameterOnly: true);
                }, DispatcherPriority.Input);
                menu.Items.Add(callSites);
            }
            if ((atParameterDeclaration || parameter is not null) && owner.CanOpenWorkspaceQuickOpen &&
                runspace is { IsBusy: false, IsDebuggerStopped: false })
            {
                var renameParameter = new MenuItem { Header = "Rename Parameter..." };
                renameParameter.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (CanUseTarget()) _ = window.ShowWorkspaceSymbolRenameAsync(offset);
                }, DispatcherPriority.Input);
                menu.Items.Add(renameParameter);
            }
            if (hasVariableActions)
            {
                var rename = new MenuItem { Header = "Rename Local Variable..." };
                rename.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (CanUseTarget())
                        _ = window.ShowLocalVariableRenameAsync(offset);
                }, DispatcherPriority.Input);
                menu.Items.Add(rename);
            }
            if (selection is not null)
            {
                if (CanRunSelection(owner))
                {
                    var run = new MenuItem { Header = "Run Selection", InputGesture = MainWindow.RunSelectionGesture };
                    run.Click += async (_, _) =>
                    {
                        if (IsCurrentContext() && ReferenceEquals(version, Editor.Document.Version) &&
                            Editor.SelectionStart == selectionStart && Editor.SelectionLength == selectionLength)
                            await RunSelectionAsync(owner);
                    };
                    menu.Items.Add(run);
                }
                var format = new MenuItem { Header = "Format Selection" };
                format.Click += async (_, _) =>
                {
                    if (IsCurrentContext() && ReferenceEquals(version, Editor.Document.Version) && Editor.SelectionStart == selectionStart &&
                        Editor.SelectionLength == selectionLength) await FormatEditorAsync(selectionOnly: true);
                };
                menu.Items.Add(format);
            }
            if (menu.Items.Count == 0)
            {
                return;
            }
            menu.Closed += (_, _) => textView.ClearValue(ContextMenuProperty);
            textView.ContextMenu = menu;
            menu.Open(textView);
        }

        bool IsCurrentContext() => ReferenceEquals(DataContext, document) &&
            ReferenceEquals(document, owner.SelectedDocument) && ReferenceEquals(runspace, owner.SelectedRunspace) &&
            sourcePathRevision == document.SourcePathRevision;

        bool CanUseTarget() => IsCurrentContext() && ReferenceEquals(version, Editor.Document.Version) && Editor.CaretOffset == caret;

        bool CanAddWatch(MainWindowViewModel.EditorWatchTarget target) => IsCurrentContext() &&
            ReferenceEquals(version, Editor.Document.Version) && owner.IsCurrentEditorWatch(target) &&
            (selection is null || Editor.SelectionStart == selectionStart && Editor.SelectionLength == selectionLength);

        bool HasExistingContextActions() =>
            HasMenu(textView) || HasMenu(Editor.TextArea) || HasMenu(Editor);

        static bool HasMenu(Control control) => control.ContextMenu is not null || control.ContextFlyout is not null;
    }
}
