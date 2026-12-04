using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DocumentTabStripUiTests
{
    [AvaloniaFact]
    public async Task KeyboardTabMenuWaitsForReleaseAndDoesNotFollowFocusToAnotherTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var tabs = new TabStrip(window);
        AddDocuments(vm, 1);
        var active = vm.SelectedDocument!;
        var other = vm.Documents.First();
        await UiTestHost.WaitForAsync(() => tabs.Headers.Length == 2 && tabs.IsRevealed(active) &&
            tabs.Header(other) is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
        var first = tabs.Header(active);
        var second = tabs.Header(other);
        Assert.True(first.Focus());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        Assert.Null(first.ContextMenu);
        Assert.True(second.Focus());
        window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        Assert.Null(first.ContextMenu);
        Assert.Null(second.ContextMenu);

        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        Assert.Null(second.ContextMenu);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => second.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Pin Tab") && item.Bounds.Height > 0));
        Assert.Null(first.ContextMenu);
        var pin = second.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Pin Tab"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "document-tab-keyboard-menu.png", shell.ContentRoot)));
        Click(TopLevel.GetTopLevel(pin)!, pin);
        await UiTestHost.WaitForAsync(() => other.IsPinned);
        Assert.False(active.IsPinned);
    }

    [AvaloniaFact]
    public async Task PartialTabsCannotExposeAnUnidentifiedCloseButton()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var tabs = new TabStrip(window);
        var neighbor = vm.SelectedDocument!;
        vm.NewDocumentCommand.Execute(null);
        var active = vm.SelectedDocument!;
        active.Title = "01 Coastal relay survey [station readings].ps1";
        await UiTestHost.WaitForAsync(() => tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(active) &&
            tabs.Headers.Length == 2 && Partial(tabs.Header(neighbor)));
        var clipped = tabs.Header(neighbor);
        var close = Find<Button>(clipped, "DocumentCloseButton");
        var closeInViewport = RelativeTo(close, tabs.Viewport);
        Assert.InRange(closeInViewport.Center.X, 0, tabs.Viewport.Viewport.Width);
        Assert.False(clipped.IsHitTestVisible);
        Click(window, close);
        Assert.Contains(neighbor, vm.Documents);
        Assert.Same(active, vm.SelectedDocument);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "document-tabs-clean-minimum.png", shell.ContentRoot)));

        Assert.True(tabs.Header(active).Focus());
        KeyPress(window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(neighbor) && clipped.IsHitTestVisible);
        Assert.Same(neighbor, vm.SelectedDocument);

        Click(window, tabs.Overflow);
        var picker = await GetOpenDocumentsAsync(window);
        await PickDocumentAsync(picker, "Coastal relay");
        await UiTestHost.WaitForAsync(() => !picker.IsVisible && tabs.IsRevealed(active) && !clipped.IsHitTestVisible);
        Assert.True(tabs.Overflow.Focus());
        window.Width = 1040;
        await UiTestHost.WaitForAsync(() => !tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(active) && clipped.IsHitTestVisible);
        Assert.False(Partial(clipped));
        Assert.True(tabs.Header(active).IsFocused);

        bool Partial(TabItem item)
        {
            var bounds = RelativeTo(item, tabs.Viewport);
            return bounds.Left < -1 && bounds.Right > 18 && bounds.Right < tabs.Viewport.Viewport.Width;
        }
    }

    [AvaloniaFact]
    public async Task ManyTabsStayOnOneRowAndResizeRevealsSelectionWithoutTakingFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var tabs = new TabStrip(window);
        var originalHeight = tabs.Strip.Bounds.Height;
        Assert.InRange(originalHeight, 20, 28);
        Assert.False(tabs.Overflow.IsEffectivelyVisible);

        AddDocuments(vm, 11);
        vm.SelectedDocument = vm.Documents[0];
        await UiTestHost.WaitForAsync(() => tabs.Headers.Length == 12 && tabs.IsRevealed(vm.Documents[0]));
        var document = vm.Documents[3];
        vm.SelectedDocument = document;
        await UiTestHost.WaitForAsync(() => tabs.Headers.Length == 12 && tabs.IsRevealed(document));
        Assert.Equal(0, tabs.Viewport.Offset.X);

        var command = Find<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        foreach (var width in new[] { 1440, 1040, 800 })
        {
            window.Width = width;
            await UiTestHost.WaitForAsync(() => window.Bounds.Width == width && tabs.IsRevealed(document));
            Assert.True(command.IsFocused);
            Assert.True(tabs.Overflow.IsEffectivelyVisible);
            Assert.Equal(originalHeight, tabs.Strip.Bounds.Height);
            var headers = tabs.Headers;
            Assert.Equal(12, headers.Length);
            foreach (var tab in headers)
            {
                var bounds = RelativeTo(tab, tabs.Viewport);
                Assert.InRange(bounds.Top, 0, 2);
                Assert.InRange(tabs.Viewport.Bounds.Height - bounds.Bottom, 0, 2);
            }

            Assert.All(headers.Zip(headers.Skip(1)), pair =>
                Assert.True(RelativeTo(pair.First, tabs.Viewport).Right <= RelativeTo(pair.Second, tabs.Viewport).Left));
            Assert.Contains(headers, tab => RelativeTo(tab, tabs.Viewport).Left >= tabs.Viewport.Bounds.Width);
            var overflow = RelativeTo(tabs.Overflow, tabs.Strip);
            var split = RelativeTo(tabs.Split, tabs.Strip);
            Assert.InRange(overflow.Width, 22, 28);
            Assert.InRange(overflow.Height, 20, originalHeight);
            Assert.Equal(tabs.Strip.Bounds.Width, split.Right, 1);
            Assert.Equal(split.Left, overflow.Right, 1);
            Assert.Equal(overflow.Left, RelativeTo(tabs.Viewport, tabs.Strip).Right, 1);

            var editor = RelativeTo(Find<Border>(window, "EditorSurface"), tabs.Control);
            var strip = RelativeTo(tabs.Strip, tabs.Control);
            Assert.Equal(strip.Left, editor.Left, 1);
            Assert.Equal(strip.Right, editor.Right, 1);
            Assert.InRange(editor.Top - strip.Bottom, 0, 2);
            var underline = Find<Border>(tabs.Header(document), "PART_SelectedPipe");
            Assert.True(underline.IsEffectivelyVisible);
            var underlineBounds = RelativeTo(underline, tabs.Control);
            Assert.InRange(underlineBounds.Height, 1, 3);
            Assert.Equal(editor.Top, underlineBounds.Bottom, precision: 1);
        }

        Assert.True(tabs.Viewport.Offset.X > 0);
        var path = Path.Combine(shell.ContentRoot, "scripts", "61-Command-Hover-Demo.ps1");
        await vm.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        var last = vm.Documents[^1];
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(last));
        Assert.True(command.IsFocused);
        last.Text += "\n# unsaved";
        await UiTestHost.WaitForAsync(() => Find<Control>(tabs.Header(last), "DocumentTabDirtyMark").IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "document-tabs-overflow-800.png", shell.ContentRoot)));

        vm.SelectedDocument = vm.Documents[0];
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(vm.Documents[0]));
        Assert.Equal(0, tabs.Viewport.Offset.X);
        Assert.True(command.IsFocused);
        await vm.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(last));
        Assert.Equal(13, vm.Documents.Count);
        Assert.True(command.IsFocused);
    }

    [AvaloniaFact]
    public async Task OverflowClearsAsSoonAsTabsFitAfterResizeOrClose()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var tabs = new TabStrip(window);
        window.Width = 800;
        AddDocuments(vm, 4);
        var last = vm.Documents[^1];
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800 && tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(last));

        var fittingWidth = Math.Ceiling(window.Bounds.Width + tabs.Viewport.Extent.Width - tabs.AvailableWidth) + 2;
        window.Width = fittingWidth;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == fittingWidth && !tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(last));
        Assert.Equal(tabs.AvailableWidth, tabs.Viewport.Viewport.Width, 1);
        Assert.Equal(0, tabs.Viewport.Offset.X);

        window.Width = 800;
        await UiTestHost.WaitForAsync(() => tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(last));
        foreach (var document in vm.Documents.Skip(1).ToArray())
        {
            await vm.CloseDocumentCommand.ExecuteAsync(document);
        }

        var remaining = Assert.Single(vm.Documents);
        await UiTestHost.WaitForAsync(() => !tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(remaining));
        Assert.Equal(0, tabs.Viewport.Offset.X);
    }

    [AvaloniaFact]
    public async Task KeyboardAndPointerReachClippedTabsAndTheirRealCloseTargets()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var tabs = new TabStrip(window);
        window.Width = 800;
        AddDocuments(vm, 7);
        var first = vm.Documents[0];
        var last = vm.Documents[^1];
        vm.SelectedDocument = first;
        await UiTestHost.WaitForAsync(() => tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(first));

        Click(window, Find<Control>(tabs.Header(vm.Documents[1]), "DocumentTabTitle"));
        Assert.Same(vm.Documents[1], vm.SelectedDocument);
        Assert.True(tabs.Header(vm.Documents[1]).IsFocused);
        foreach (var document in vm.Documents.Skip(2))
        {
            KeyPress(window, Key.Right, PhysicalKey.ArrowRight);
            await UiTestHost.WaitForAsync(() => tabs.IsRevealed(document));
            Assert.True(tabs.Header(document).IsFocused);
        }

        KeyPress(window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(vm.Documents[^2]));
        Assert.True(tabs.Viewport.Offset.X > 0);

        var command = Find<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        KeyPress(window, Key.E, PhysicalKey.E, RawInputModifiers.Control);
        var editor = Find<TextEditor>(window, "Editor");
        Assert.True(editor.TextArea.IsFocused);
        window.KeyTextInput("# unsaved tab");
        var dirty = vm.SelectedDocument!;
        Assert.True(dirty.IsDirty);
        Assert.True(Find<Control>(tabs.Header(dirty), "DocumentTabDirtyMark").IsEffectivelyVisible);

        Assert.True(tabs.Overflow.Focus());
        KeyPress(window, Key.Enter, PhysicalKey.Enter);
        var picker = await GetOpenDocumentsAsync(window);
        var model = Assert.IsType<OpenDocumentsViewModel>(picker.DataContext);
        Assert.Equal(vm.Documents.Count, model.Matches.Count);
        Assert.Same(dirty, model.Selected!.Document);
        Assert.Contains("Unsaved", model.Selected.State);
        await PickDocumentAsync(picker, first.Title);
        await UiTestHost.WaitForAsync(() => !picker.IsVisible && tabs.IsRevealed(first));
        Assert.Equal(0, tabs.Viewport.Offset.X);

        Click(window, tabs.Overflow);
        picker = await GetOpenDocumentsAsync(window);
        Assert.Same(first, vm.SelectedDocument);
        await PickDocumentAsync(picker, last.Title);
        await UiTestHost.WaitForAsync(() => !picker.IsVisible && tabs.IsRevealed(last));

        await CloseAsync(dirty, "CancelChangesButton");
        Assert.Contains(dirty, vm.Documents);
        Assert.True(dirty.IsDirty);
        Assert.Same(last, vm.SelectedDocument);
        await CloseAsync(dirty, "DiscardChangesButton");
        await UiTestHost.WaitForAsync(() => !vm.Documents.Contains(dirty) && tabs.IsRevealed(last));

        Click(window, Find<Button>(tabs.Header(last), "DocumentCloseButton"));
        await UiTestHost.WaitForAsync(() => !vm.Documents.Contains(last) && tabs.IsRevealed(vm.Documents[^1]));

        async Task CloseAsync(DocumentTabViewModel document, string action)
        {
            var close = Find<Button>(tabs.Header(document), "DocumentCloseButton");
            var bounds = RelativeTo(close, tabs.Viewport);
            Assert.InRange(bounds.Width, 16, 24);
            Assert.InRange(bounds.Height, 16, 24);
            Assert.True(bounds.Left >= 0 && bounds.Right <= tabs.Viewport.Bounds.Width);
            Click(window, close);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DocumentConfirmationWindow>()
                .Any(dialog => dialog.IsVisible && dialog.Bounds.Height > 0));
            var dialog = Assert.Single(window.OwnedWindows.OfType<DocumentConfirmationWindow>());
            Assert.Equal(document.Title, dialog.FindControl<TextBlock>("DocumentName")!.Text);
            Assert.Same(last, vm.SelectedDocument);
            Click(dialog, dialog.FindControl<Button>(action)!);
            await UiTestHost.WaitForAsync(() => !vm.CloseDocumentCommand.IsRunning);
        }
    }

    [AvaloniaFact]
    public async Task PinPromotesPreviewAndBulkCloseKeepsPinnedEdits()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var tabs = new TabStrip(window);
        AddDocuments(vm, 3);
        var first = vm.Documents[0];
        var second = vm.Documents[1];
        var preview = vm.Documents[2];
        var active = vm.Documents[3];
        preview.IsPreview = true;
        await UiTestHost.WaitForAsync(() => tabs.Headers.Length == 4 && tabs.IsRevealed(active));

        var header = tabs.Header(preview);
        var point = RelativeTo(Find<Control>(header, "DocumentTabTitle"), window).Center;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => header.ContextMenu is { IsOpen: true });
        var pin = header.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Pin Tab"));
        await UiTestHost.WaitForAsync(() => pin.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(pin)!, pin);
        await UiTestHost.WaitForAsync(() => preview.IsPinned && tabs.IsRevealed(active));
        Assert.Equal([preview, first, second, active], vm.Documents);
        Assert.False(preview.IsPreview);
        Assert.Same(active, vm.SelectedDocument);
        Assert.True(Find<Control>(tabs.Header(preview), "DocumentTabPinMark").IsEffectivelyVisible);
        Assert.False(Find<Button>(tabs.Header(preview), "DocumentCloseButton").IsEffectivelyVisible);

        Assert.True(vm.TryToggleDocumentPin(second));
        preview.Text += "\n# Keep pinned edits";
        await vm.CloseOtherDocumentsCommand.ExecuteAsync(active);
        Assert.Equal([preview, second, active], vm.Documents);
        Assert.True(preview.IsDirty);
        Assert.Same(active, vm.SelectedDocument);
        Assert.True(vm.TryToggleDocumentPin(preview));
        Assert.Equal([second, preview, active], vm.Documents);
        await vm.CloseDocumentCommand.ExecuteAsync(second);
        Assert.Equal([preview, active], vm.Documents);
    }

    [AvaloniaFact]
    public async Task DragAndKeyboardReorderTabsWithoutChangingTheActiveBuffer()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var tabs = new TabStrip(window);
        AddDocuments(vm, 3);
        var pinned = vm.Documents[0];
        var first = vm.Documents[1];
        var active = vm.Documents[2];
        var last = vm.Documents[3];
        Assert.True(vm.TryToggleDocumentPin(pinned));
        vm.SelectedDocument = active;
        active.Text = "# Deployment checks\nGet-Process | Select-Object -First 5\n";
        active.CaretOffset = 8;
        var command = Find<TextBox>(window, "CommandBox");
        command.Text = "Get-Location";
        await UiTestHost.WaitForAsync(() => tabs.Headers.Length == 4 && tabs.IsRevealed(active));
        var originalText = active.Text;
        var marker = Find<Control>(window, "DocumentTabDropMarker");

        StartDrag();
        var blocked = RelativeTo(tabs.Header(pinned), window).Center;
        window.MouseMove(blocked, RawInputModifiers.LeftMouseButton);
        Assert.False(marker.IsVisible);
        var target = RelativeTo(tabs.Header(last), window);
        var end = new Point(target.Right - 4, target.Center.Y);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        await UiTestHost.WaitForAsync(() => marker.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "document-tab-arrangement.png", shell.ContentRoot)));
        KeyPress(window, Key.Escape, PhysicalKey.Escape);
        window.MouseUp(end, MouseButton.Left);
        Assert.False(marker.IsVisible);
        Assert.Equal([pinned, first, active, last], vm.Documents);

        StartDrag();
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        await UiTestHost.WaitForAsync(() => marker.IsEffectivelyVisible);
        window.MouseUp(end, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(active));
        Assert.Equal([pinned, first, last, active], vm.Documents);

        Assert.True(tabs.Header(active).Focus());
        var modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
        KeyPress(window, Key.PageUp, PhysicalKey.PageUp, modifiers);
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(active) && tabs.Header(active).IsFocused);
        Assert.Equal([pinned, first, active, last], vm.Documents);
        KeyPress(window, Key.PageUp, PhysicalKey.PageUp, modifiers);
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(active) && tabs.Header(active).IsFocused);
        KeyPress(window, Key.PageUp, PhysicalKey.PageUp, modifiers);
        Assert.Equal([pinned, active, first, last], vm.Documents);
        Assert.Same(active, tabs.Control.SelectedItem);
        Assert.Same(active, vm.SelectedDocument);
        Assert.Equal(originalText, active.Text);
        Assert.Equal(8, active.CaretOffset);
        Assert.Equal("Get-Location", command.Text);

        void StartDrag()
        {
            var origin = RelativeTo(Find<Control>(tabs.Header(active), "DocumentTabTitle"), window).Center;
            window.MouseDown(origin, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task TabDragScrollsOverflowAndCancelsOutsideTheStrip()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var tabs = new TabStrip(window);
        window.Width = 800;
        AddDocuments(vm, 10);
        var order = vm.Documents.ToArray();
        vm.SelectedDocument = order[0];
        await UiTestHost.WaitForAsync(() => tabs.Overflow.IsEffectivelyVisible && tabs.IsRevealed(order[0]));
        var origin = RelativeTo(Find<Control>(tabs.Header(order[0]), "DocumentTabTitle"), window).Center;
        var bounds = RelativeTo(tabs.Viewport, window);
        var edge = new Point(bounds.Right - 5, bounds.Center.Y);
        window.MouseDown(origin, MouseButton.Left);
        window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
        await UiTestHost.WaitForAsync(() => tabs.Viewport.Offset.X >= 44);
        var outside = new Point(edge.X, bounds.Bottom + 35);
        window.MouseMove(outside, RawInputModifiers.LeftMouseButton);
        window.MouseUp(outside, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => tabs.IsRevealed(order[0]));
        Assert.False(Find<Control>(window, "DocumentTabDropMarker").IsVisible);
        Assert.Equal(order, vm.Documents);
    }

    private static void AddDocuments(MainWindowViewModel viewModel, int count)
    {
        for (var i = 0; i < count; i++)
        {
            viewModel.NewDocumentCommand.Execute(null);
        }
    }

    private static T Find<T>(Visual root, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(root, name);

    private static Rect RelativeTo(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Click(TopLevel window, Control control)
    {
        var position = RelativeTo(control, window).Center;
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
    }

    private static void KeyPress(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    private static async Task<OpenDocumentsWindow> GetOpenDocumentsAsync(Window owner)
    {
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<OpenDocumentsWindow>().Any(picker => picker.IsVisible));
        return Assert.Single(owner.OwnedWindows.OfType<OpenDocumentsWindow>(), picker => picker.IsVisible);
    }

    private static async Task PickDocumentAsync(OpenDocumentsWindow picker, string query)
    {
        var input = Find<TextBox>(picker, "OpenDocumentsQuery");
        var results = Find<ListBox>(picker, "OpenDocumentsResults");
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        picker.KeyTextInput(query);
        await UiTestHost.WaitForAsync(() => results.ItemCount == 1);
        picker.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    }

    private sealed class TabStrip(Window window)
    {
        public TabControl Control { get; } = Find<TabControl>(window, "DocumentTabs");
        public Grid Strip { get; } = Find<Grid>(window, "DocumentTabStrip");
        public ScrollViewer Viewport { get; } = Find<ScrollViewer>(window, "DocumentTabViewport");
        public Button Overflow { get; } = Find<Button>(window, "DocumentTabOverflow");
        public Button Split { get; } = Find<Button>(window, "DocumentSplitButton");
        public double AvailableWidth => Strip.Bounds.Width - Split.Bounds.Width;
        public TabItem[] Headers => Viewport.GetVisualDescendants().OfType<TabItem>().ToArray();

        public TabItem Header(DocumentTabViewModel document) => Headers.Single(tab => ReferenceEquals(tab.DataContext, document));

        public bool IsRevealed(DocumentTabViewModel document)
        {
            if (Headers.SingleOrDefault(tab => tab.IsSelected && ReferenceEquals(tab.DataContext, document)) is not { } header)
            {
                return false;
            }

            var bounds = RelativeTo(header, Viewport);
            return bounds.Width > 0 && bounds.Left >= -0.5 && bounds.Right <= Viewport.Viewport.Width + 0.5;
        }
    }
}
