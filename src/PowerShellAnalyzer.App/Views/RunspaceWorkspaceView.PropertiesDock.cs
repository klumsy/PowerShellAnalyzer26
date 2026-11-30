using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    internal event EventHandler? PropertiesPointerLayoutChange;

    private const double MinimumDockedPropertiesWidth = 220;
    private const double MinimumDockedOutputWidth = 248;
    private const double DefaultDockedPropertiesWidth = 240;
    private const double OutputPropertiesSplitterWidth = 4;
    internal const double MinimumOutputDockSpan = MinimumDockedOutputWidth + OutputPropertiesSplitterWidth + MinimumDockedPropertiesWidth;
    private long _outputDockLayoutRevision;

    private InspectorToolView? DockedPropertiesView => OutputPropertiesHost.Children.FirstOrDefault() as InspectorToolView;

    private void ConfigureOutputPropertiesDock()
    {
        DockPropertiesButton.AddHandler(PointerPressedEvent, OnPropertiesLayoutPointerPressed, RoutingStrategies.Tunnel);
        HideOutputPropertiesButton.AddHandler(PointerPressedEvent, OnPropertiesLayoutPointerPressed, RoutingStrategies.Tunnel);
        var column = OutputDockGrid.ColumnDefinitions[2];
        RunspaceTabViewModel? dragOwner = null;
        var dragRevision = 0L;
        var widthBeforeDrag = 0d;
        var widthBeforeKey = 0d;
        OutputDockGrid.SizeChanged += (_, args) =>
        {
            if (args.WidthChanged)
            {
                SyncOutputPropertiesLayout();
            }
        };
        OutputPropertiesSplitter.AddHandler(Thumb.DragStartedEvent, (_, _) =>
        {
            dragOwner = _trackedRunspace;
            dragRevision = _outputDockLayoutRevision;
            widthBeforeDrag = column.Width.Value;
        }, handledEventsToo: true);
        OutputPropertiesSplitter.AddHandler(Thumb.DragCompletedEvent, (_, _) =>
        {
            if (dragRevision == _outputDockLayoutRevision)
            {
                SaveRequestedWidth(dragOwner, widthBeforeDrag);
            }
            else
            {
                SyncOutputPropertiesLayout();
            }
            dragOwner = null;
        }, handledEventsToo: true);
        OutputPropertiesSplitter.AddHandler(KeyDownEvent, (_, _) => widthBeforeKey = column.Width.Value, RoutingStrategies.Tunnel);
        OutputPropertiesSplitter.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.Left or Key.Right && OutputPropertiesSplitter.IsFocused)
            {
                SaveRequestedWidth(_trackedRunspace, widthBeforeKey);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        void SaveRequestedWidth(RunspaceTabViewModel? owner, double before)
        {
            if (owner is not null && ReferenceEquals(owner, _trackedRunspace) && OutputPropertiesSplitter.IsVisible &&
                before > 0 && column.Width.Value != before)
            {
                owner.PreferredOutputPropertiesWidth = column.Width.Value;
            }
        }
    }

    private void OnPropertiesLayoutPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            PropertiesPointerLayoutChange?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void SetDockedPropertiesView(InspectorToolView? properties)
    {
        OutputPropertiesHost.Children.Clear();
        if (properties is not null)
        {
            OutputPropertiesHost.Children.Add(properties);
        }
        SyncOutputPropertiesLayout();
    }

    internal void FocusPropertiesDockControl() => DockPropertiesButton.Focus();

    internal void ResetOutputPropertiesLayout()
    {
        if (_trackedRunspace is { } runspace)
        {
            runspace.PreferredOutputPropertiesWidth = null;
            runspace.IsOutputPropertiesVisible = true;
            SyncOutputPropertiesLayout();
        }
    }

    private void SyncOutputPropertiesLayout()
    {
        _outputDockLayoutRevision++;
        var runspace = _viewModel?.SelectedRunspace;
        var requested = runspace is { IsPropertiesDockedInOutput: true, IsOutputPropertiesVisible: true };
        var maxWidth = Math.Max(0, OutputDockGrid.Bounds.Width - MinimumDockedOutputWidth - OutputPropertiesSplitterWidth);
        var fits = maxWidth >= MinimumDockedPropertiesWidth;
        var show = requested && fits && DockedPropertiesView is not null;
        var columns = OutputDockGrid.ColumnDefinitions;

        if (!show && OutputPropertiesPane.IsVisible)
        {
            var inspectorHadFocus = DockedPropertiesView?.PrepareForLayoutChange() == true;
            if (inspectorHadFocus || OutputPropertiesSplitter.IsFocused || HideOutputPropertiesButton.IsFocused)
            {
                FocusPropertiesDockControl();
            }
        }

        columns[0].MinWidth = show ? MinimumDockedOutputWidth : 0;
        columns[1].Width = new GridLength(show ? OutputPropertiesSplitterWidth : 0);
        columns[2].MinWidth = show ? MinimumDockedPropertiesWidth : 0;
        columns[2].MaxWidth = show ? maxWidth : double.PositiveInfinity;
        columns[2].Width = new GridLength(show
            ? Math.Clamp(runspace!.PreferredOutputPropertiesWidth ?? DefaultDockedPropertiesWidth, MinimumDockedPropertiesWidth, maxWidth)
            : 0);
        OutputPropertiesSplitter.IsVisible = OutputPropertiesPane.IsVisible = show;

        var hint = requested && !fits ? "Output Properties is docked. Widen the output area to show it."
            : runspace is { IsPropertiesDockedInOutput: true } ? "Undock Properties. F4 hides or shows docked Properties."
            : "Dock Properties in Output";
        ToolTip.SetTip(DockPropertiesButton, hint);
        AutomationProperties.SetHelpText(DockPropertiesButton, hint);
    }
}
