using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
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
    private const string TuckedPropertiesHint = "Output Properties are tucked for space. Widen the window or make more room in Output. Properties will return automatically when they fit.";
    private static readonly Geometry PropertiesShownIcon = Geometry.Parse("M0,6 Q6,-2 12,6 Q6,14 0,6 Z M2,6 Q6,11 10,6 Q6,1 2,6 Z M6,4.5 A1.5,1.5 0 1 0 6,7.5 A1.5,1.5 0 1 0 6,4.5 Z");
    private static readonly Geometry PropertiesHiddenIcon = Geometry.Parse("M0,6 Q6,-2 12,6 Q10,8.6 8,9.5 L7,8.5 Q8.5,7.8 10,6 Q6,1 2,6 Q3.3,7.7 5,8.5 L6.5,10 Q3.3,10.5 0,6 Z M1,0 L12,11 L11,12 L0,1 Z");
    private static readonly Geometry PropertiesTuckedIcon = Geometry.Parse("M0,1 H12 V11 H0 Z M1,2 V10 H11 V2 Z M9,2 H10 V10 H9 Z M3,5.5 H6 L4.5,4 L5.3,3.2 L8,6 L5.3,8.8 L4.5,8 L6,6.5 H3 Z");
    private long _outputDockLayoutRevision;
    private OutputPropertiesPresentation _outputPropertiesPresentation;
    private readonly Flyout _outputPropertiesRestoreGuide = new()
    {
        Content = new TextBlock { Text = TuckedPropertiesHint, TextWrapping = TextWrapping.Wrap, MaxWidth = 240 }
    };

    private InspectorToolView? DockedPropertiesView => OutputPropertiesHost.Children.FirstOrDefault() as InspectorToolView;

    private void ConfigureOutputPropertiesDock()
    {
        DockPropertiesButton.AddHandler(PointerPressedEvent, OnPropertiesLayoutPointerPressed, RoutingStrategies.Tunnel);
        OutputPropertiesVisibilityButton.AddHandler(PointerPressedEvent, OnPropertiesLayoutPointerPressed, RoutingStrategies.Tunnel);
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
            runspace.IsOutputPropertiesVisibilityRequested = true;
            SyncOutputPropertiesLayout();
        }
    }

    private void SyncOutputPropertiesLayout()
    {
        _outputDockLayoutRevision++;
        var runspace = _viewModel?.SelectedRunspace;
        var docked = runspace is { IsPropertiesDockedInOutput: true };
        var requested = runspace is { IsPropertiesDockedInOutput: true, IsOutputPropertiesVisibilityRequested: true };
        var maxWidth = Math.Max(0, OutputDockGrid.Bounds.Width - MinimumDockedOutputWidth - OutputPropertiesSplitterWidth);
        var fits = maxWidth >= MinimumDockedPropertiesWidth;
        var show = requested && fits && DockedPropertiesView is not null;
        var columns = OutputDockGrid.ColumnDefinitions;

        SyncOutputPropertiesControls(!docked ? OutputPropertiesPresentation.Undocked
            : requested && !fits ? OutputPropertiesPresentation.Tucked
            : show ? OutputPropertiesPresentation.Shown
            : OutputPropertiesPresentation.Hidden);

        if (!show && OutputPropertiesPane.IsVisible)
        {
            var inspectorHadFocus = DockedPropertiesView?.PrepareForLayoutChange() == true;
            if (inspectorHadFocus || OutputPropertiesSplitter.IsFocused || HideOutputPropertiesButton.IsFocused)
            {
                if (docked)
                {
                    OutputPropertiesVisibilityButton.Focus();
                }
                else
                {
                    FocusPropertiesDockControl();
                }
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
    }

    private void SyncOutputPropertiesControls(OutputPropertiesPresentation presentation)
    {
        if (_outputPropertiesPresentation == presentation)
        {
            return;
        }

        _outputPropertiesPresentation = presentation;
        _outputPropertiesRestoreGuide.Hide();
        OutputPropertiesVisibilityButton.Flyout = presentation == OutputPropertiesPresentation.Tucked
            ? _outputPropertiesRestoreGuide
            : null;
        var docked = presentation != OutputPropertiesPresentation.Undocked;
        if (!docked && OutputPropertiesVisibilityButton.IsFocused)
        {
            FocusPropertiesDockControl();
        }

        OutputPropertiesVisibilityButton.IsVisible = docked;
        var pinHint = docked ? "Undock Properties from Output" : "Dock Properties in Output";
        ToolTip.SetTip(DockPropertiesButton, pinHint);
        AutomationProperties.SetHelpText(DockPropertiesButton, pinHint);

        if (!docked)
        {
            return;
        }

        var (label, icon, name, hint) = presentation switch
        {
            OutputPropertiesPresentation.Shown => ("Properties shown", PropertiesShownIcon,
                "Output Properties shown. Hide Properties", "Hide docked Properties (F4)."),
            OutputPropertiesPresentation.Tucked => ("Properties tucked", PropertiesTuckedIcon,
                "Output Properties tucked for space. Show restore guidance", TuckedPropertiesHint),
            _ => ("Properties hidden", PropertiesHiddenIcon,
                "Output Properties hidden. Restore Properties", "Restore docked Properties when space allows (F4).")
        };
        OutputPropertiesVisibilityLabel.Text = label;
        OutputPropertiesVisibilityIcon.Data = icon;
        ToolTip.SetTip(OutputPropertiesVisibilityButton, hint);
        AutomationProperties.SetName(OutputPropertiesVisibilityButton, name);
        AutomationProperties.SetHelpText(OutputPropertiesVisibilityButton, hint);
    }

    private void OnOutputPropertiesVisibilityClick(object? sender, RoutedEventArgs args)
    {
        if (_outputPropertiesPresentation is OutputPropertiesPresentation.Shown or OutputPropertiesPresentation.Hidden)
        {
            _viewModel?.TogglePropertyPaneCommand.Execute(null);
        }
    }

    private enum OutputPropertiesPresentation
    {
        Undocked,
        Shown,
        Hidden,
        Tucked
    }
}
