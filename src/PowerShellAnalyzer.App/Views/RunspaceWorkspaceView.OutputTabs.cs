using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const double OutputTabEdgeTolerance = 0.01;
    private Grid? _outputTabStrip;
    private ScrollViewer? _outputTabViewport;
    private Button? _outputTabOverflow;
    private bool _outputTabUpdateQueued;
    private bool _revealOutputTab;

    private void ConfigureOutputTabs()
    {
        ResultTabControl.TemplateApplied += OnOutputTabsTemplateApplied;
        ResultTabControl.SelectionChanged += (_, e) =>
        {
            if (e.Source == ResultTabControl)
            {
                QueueOutputTabUpdate();
            }
        };
    }

    private void OnOutputTabsTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        if (_outputTabViewport is not null)
        {
            _outputTabViewport.ScrollChanged -= OnOutputTabScrollChanged;
        }

        _outputTabStrip = e.NameScope.Get<Grid>("OutputTabStrip");
        _outputTabViewport = e.NameScope.Get<ScrollViewer>("OutputTabViewport");
        _outputTabOverflow = e.NameScope.Get<Button>("OutputTabOverflow");
        _outputTabOverflow.Flyout = CreateOutputTabMenu();
        _outputTabViewport.ScrollChanged += OnOutputTabScrollChanged;
        QueueOutputTabUpdate();
    }

    private MenuFlyout CreateOutputTabMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var entries = ResultTabControl.Items.Cast<TabItem>().Select((tab, index) =>
        {
            var item = new MenuItem { Header = tab.Header, ToggleType = MenuItemToggleType.Radio };
            item.Click += (_, _) =>
            {
                ResultTabControl.SelectedIndex = index;
                QueueOutputTabUpdate();
            };
            return item;
        }).ToArray();
        menu.ItemsSource = entries;
        menu.Opening += (_, _) =>
        {
            for (var index = 0; index < entries.Length; index++)
            {
                entries[index].IsChecked = index == ResultTabControl.SelectedIndex;
            }
        };
        return menu;
    }

    private void OnOutputTabScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        var resized = e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0;
        if (resized || e.OffsetDelta.X != 0)
        {
            QueueOutputTabUpdate(revealActive: resized);
        }
    }

    private void QueueOutputTabUpdate(bool revealActive = true)
    {
        _revealOutputTab |= revealActive;
        if (_outputTabUpdateQueued)
        {
            return;
        }

        _outputTabUpdateQueued = true;
        Dispatcher.UIThread.Post(UpdateOutputTabViewport, DispatcherPriority.Loaded);
    }

    private void UpdateOutputTabViewport()
    {
        _outputTabUpdateQueued = false;
        var revealActive = _revealOutputTab;
        _revealOutputTab = false;
        if (_outputTabStrip is null || _outputTabViewport is null || _outputTabOverflow is null ||
            _outputTabViewport.Viewport.Width <= 0)
        {
            return;
        }

        // Do not count the overflow button against the width needed to hide it again.
        var needsOverflow = _outputTabViewport.Extent.Width > _outputTabStrip.Bounds.Width + OutputTabEdgeTolerance;
        var activeTab = ResultTabControl.ContainerFromIndex(ResultTabControl.SelectedIndex);
        if (_outputTabOverflow.IsVisible != needsOverflow)
        {
            if (!needsOverflow)
            {
                var recoverFocus = _outputTabOverflow.IsFocused || _outputTabOverflow.Flyout?.IsOpen == true;
                _outputTabOverflow.Flyout?.Hide();
                if (recoverFocus)
                {
                    activeTab?.Focus();
                }
            }

            _outputTabOverflow.IsVisible = needsOverflow;
            return; // Reveal using the new viewport after layout.
        }

        if (revealActive)
        {
            activeTab?.BringIntoView();
        }

        MaskClippedOutputHeaders(_outputTabViewport);
    }

    private void MaskClippedOutputHeaders(ScrollViewer viewport)
    {
        var viewportWidth = viewport.Viewport.Width;
        foreach (var tab in ResultTabControl.Items.OfType<TabItem>())
        {
            var clipped = false;
            if (!tab.IsSelected && tab.TranslatePoint(default, viewport) is { X: var left })
            {
                var right = left + tab.Bounds.Width;
                clipped = left < viewportWidth && right > 0 &&
                    (left < -OutputTabEdgeTolerance || right > viewportWidth + OutputTabEdgeTolerance);
            }

            // The empty clip also hides the focus adorner without removing the native tab from navigation.
            tab.Classes.Set("clipped-output-header", clipped);
        }
    }
}
