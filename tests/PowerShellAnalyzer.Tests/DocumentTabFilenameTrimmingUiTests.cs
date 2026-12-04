using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DocumentTabFilenameTrimmingUiTests
{
    [AvaloniaFact]
    public async Task LongSiblingFilenamesKeepDistinctSuffixesInCompactTabs()
    {
        const string commonPrefix = "Contoso-Infrastructure-DeploymentConfiguration-RegionalOverrides";
        const string devName = commonPrefix + "-dev.ps1";
        const string prodName = commonPrefix + "-prod.ps1";
        const string devText = "# Development settings";
        const string prodText = "# Production settings";
        var cancellationToken = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-tab-filenames-");
        try
        {
            var devPath = Path.Combine(folder.FullName, devName);
            var prodPath = Path.Combine(folder.FullName, prodName);
            await File.WriteAllTextAsync(devPath, devText, cancellationToken);
            await File.WriteAllTextAsync(prodPath, prodText, cancellationToken);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            var tabs = Find<TabControl>(window, "DocumentTabs");
            var strip = Find<Grid>(tabs, "DocumentTabStrip");
            var viewport = Find<ScrollViewer>(strip, "DocumentTabViewport");
            var overflow = Find<Button>(strip, "DocumentTabOverflow");
            Border EditorSurface() => Find<Border>(tabs, "EditorSurface");
            var originalStripHeight = strip.Bounds.Height;
            var originalEditor = BoundsIn(EditorSurface(), tabs);
            Assert.InRange(originalStripHeight, 20, 28);
            Assert.True(originalEditor.Height > 0);

            await vm.OpenDocumentFromPathAsync(devPath, cancellationToken);
            await vm.OpenDocumentFromPathAsync(prodPath, cancellationToken);
            var dev = Assert.Single(vm.Documents, document => document.SourcePath == devPath);
            var prod = Assert.Single(vm.Documents, document => document.SourcePath == prodPath);
            await LayoutAsync();
            Assert.False(overflow.IsEffectivelyVisible);
            AssertEditor(prod, prodText);
            AssertLayoutUnchanged();

            var devTitle = AssertCompactTab(dev, devName, "-dev.ps1", isDirty: false);
            var prodTitle = AssertCompactTab(prod, prodName, "-prod.ps1", isDirty: false);
            window.Activate();
            await UiTestHost.WaitForAsync(() => window.IsActive);
            foreach (var title in new[] { devTitle, prodTitle })
            {
                ToolTip.SetShowDelay(title, 0);
                window.MouseMove(BoundsIn(title, window).Center);
                await UiTestHost.WaitForAsync(() => ToolTip.GetIsOpen(title));
                window.MouseMove(BoundsIn(EditorSurface(), window).Center);
                await UiTestHost.WaitForAsync(() => !ToolTip.GetIsOpen(title));
            }

            Click(window, devTitle);
            await LayoutAsync();
            var editor = AssertEditor(dev, devText);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = devText.Length;
            window.KeyTextInput(" (edited)");
            await LayoutAsync();
            Assert.True(dev.IsDirty);
            Assert.False(prod.IsDirty);
            AssertCompactTab(dev, devName, "-dev.ps1", isDirty: true);

            Click(window, prodTitle);
            await LayoutAsync();
            AssertEditor(prod, prodText);
            AssertCompactTab(dev, devName, "-dev.ps1", isDirty: true);
            AssertLayoutUnchanged();
            window.MouseMove(BoundsIn(EditorSurface(), window).Center);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "document-tab-filename-trimming.png", shell.ContentRoot)));

            // Force actual overflow without resizing the editor's workbench.
            for (var i = 0; i < 12; i++)
            {
                vm.NewDocumentCommand.Execute(null);
            }

            await UiTestHost.WaitForAsync(() => overflow.IsEffectivelyVisible);
            Click(window, overflow);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<OpenDocumentsWindow>().Any(picker => picker.IsVisible));
            var picker = Assert.Single(window.OwnedWindows.OfType<OpenDocumentsWindow>(), picker => picker.IsVisible);
            var query = picker.FindControl<TextBox>("OpenDocumentsQuery")!;
            var results = picker.FindControl<ListBox>("OpenDocumentsResults")!;
            await UiTestHost.WaitForAsync(() => query.IsFocused);
            picker.KeyTextInput(commonPrefix);
            await UiTestHost.WaitForAsync(() => results.ItemCount == 2 && results.GetVisualDescendants().OfType<ListBoxItem>().Count() == 2);
            AssertOverflowLabel(prodName, "-prod.ps1", prodPath);
            var devItem = AssertOverflowLabel(devName, "-dev.ps1", devPath);
            Assert.Contains("Unsaved", Assert.IsType<OpenDocumentsViewModel.Row>(devItem.DataContext).State);
            Click(picker, devItem);
            Click(picker, picker.FindControl<Button>("OpenDocumentsSwitch")!);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible && ReferenceEquals(vm.SelectedDocument, dev));
            await LayoutAsync();
            AssertEditor(dev, devText + " (edited)");
            AssertCompactTab(dev, devName, "-dev.ps1", isDirty: true);
            AssertLayoutUnchanged();

            Click(window, Find<Button>(Header(prod), "DocumentCloseButton"));
            await UiTestHost.WaitForAsync(() => !vm.Documents.Contains(prod));
            AssertEditor(dev, devText + " (edited)");

            TabItem Header(DocumentTabViewModel document) => Assert.Single(
                viewport.GetVisualDescendants().OfType<TabItem>(), header => ReferenceEquals(header.DataContext, document));

            TextBlock AssertCompactTab(DocumentTabViewModel document, string filename, string suffix, bool isDirty)
            {
                var header = Header(document);
                var title = Find<TextBlock>(header, "DocumentTabTitle");
                var dirty = Find<Control>(header, "DocumentTabDirtyMark");
                var close = Find<Button>(header, "DocumentCloseButton");
                Assert.Equal(filename, ToolTip.GetTip(title));

                var line = Assert.Single(title.TextLayout.TextLines);
                Assert.True(line.HasCollapsed, $"Expected '{filename}' to trim in {title.Bounds.Width:0.0} DIP.");
                var rendered = ShapedText(line);
                Assert.EndsWith(suffix, rendered, StringComparison.Ordinal);
                Assert.StartsWith("\u2026", rendered, StringComparison.Ordinal);
                Assert.InRange(line.Width, 1, title.Bounds.Width + 0.5);

                var tabBounds = BoundsIn(header, viewport);
                Assert.InRange(tabBounds.Left, -0.5, viewport.Viewport.Width);
                Assert.InRange(tabBounds.Right, tabBounds.Left, viewport.Viewport.Width + 0.5);
                var titleBounds = BoundsIn(title, header);
                var closeBounds = BoundsIn(close, header);
                Assert.True(close.IsEffectivelyVisible);
                Assert.InRange(closeBounds.Width, 16, 24);
                Assert.InRange(closeBounds.Height, 16, 24);
                Assert.True(closeBounds.Left >= titleBounds.Right && closeBounds.Right <= header.Bounds.Width + 0.5);
                Assert.True(closeBounds.Top >= -0.5 && closeBounds.Bottom <= header.Bounds.Height + 0.5);
                Assert.Equal(isDirty, dirty.IsEffectivelyVisible);
                if (isDirty)
                {
                    var dirtyBounds = BoundsIn(dirty, header);
                    Assert.True(dirtyBounds.Width > 0 && dirtyBounds.Height > 0);
                    Assert.True(dirtyBounds.Left >= titleBounds.Right && dirtyBounds.Right <= closeBounds.Left);
                    Assert.True(dirtyBounds.Top >= -0.5 && dirtyBounds.Bottom <= header.Bounds.Height + 0.5);
                }

                return title;
            }

            TextEditor AssertEditor(DocumentTabViewModel document, string expectedText)
            {
                Assert.Same(document, vm.SelectedDocument);
                Assert.True(Header(document).IsSelected);
                var editor = Find<TextEditor>(tabs, "Editor");
                Assert.Equal(expectedText, editor.Text);
                return editor;
            }

            void AssertLayoutUnchanged()
            {
                var editor = BoundsIn(EditorSurface(), tabs);
                Assert.Equal(originalStripHeight, strip.Bounds.Height, precision: 1);
                Assert.Equal(originalEditor.Top, editor.Top, precision: 1);
                Assert.Equal(originalEditor.Height, editor.Height, precision: 1);
            }

            ListBoxItem AssertOverflowLabel(string label, string suffix, string path)
            {
                var item = Assert.Single(results.GetVisualDescendants().OfType<ListBoxItem>(),
                    item => item.DataContext is OpenDocumentsViewModel.Row row && row.Path == path);
                var text = Assert.Single(item.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == label);
                Assert.True(text.IsEffectivelyVisible);
                var line = Assert.Single(text.TextLayout.TextLines);
                Assert.EndsWith(suffix, ShapedText(line));
                Assert.InRange(line.Width, 1, text.Bounds.Width + 0.5);
                return item;
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string ShapedText(TextLine line) => string.Concat(
        line.TextRuns.OfType<ShapedTextRun>().Select(run => run.GlyphRun.Characters.ToString()));

    private static Task LayoutAsync() => Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded).GetTask();

    private static T Find<T>(Visual root, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(root, name);

    private static Rect BoundsIn(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Click(TopLevel root, Control control)
    {
        var point = BoundsIn(control, root).Center;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }
}
