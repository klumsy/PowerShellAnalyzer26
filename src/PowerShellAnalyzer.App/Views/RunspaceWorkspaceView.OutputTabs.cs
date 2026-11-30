using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private Grid? _outputTabStrip;
    private ScrollViewer? _outputTabViewport;
    private Button? _outputTabOverflow;
    private bool _outputTabUpdateQueued;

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
        if (e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0)
        {
            QueueOutputTabUpdate();
        }
    }

    private void QueueOutputTabUpdate()
    {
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
        if (_outputTabStrip is null || _outputTabViewport is null || _outputTabOverflow is null ||
            _outputTabViewport.Viewport.Width <= 0)
        {
            return;
        }

        // Do not count the overflow button against the width needed to hide it again.
        var needsOverflow = _outputTabViewport.Extent.Width > _outputTabStrip.Bounds.Width + 0.01;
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

        activeTab?.BringIntoView();
    }
}
