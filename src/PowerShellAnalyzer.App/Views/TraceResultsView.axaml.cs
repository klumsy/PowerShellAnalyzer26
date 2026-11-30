using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class TraceResultsView : UserControl
{
    public static readonly FuncValueConverter<string, string> TraceTypeLabel = new(type =>
        type is not null && type.StartsWith("System.", StringComparison.Ordinal) && !type.AsSpan(7).Contains('.')
            ? type[7..]
            : type ?? string.Empty);

    private bool _isWide;

    public TraceResultsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Dispatcher.UIThread.Post(RestoreTraceSelection, DispatcherPriority.Loaded);
    }

    private void RestoreTraceSelection()
    {
        if (DataContext is RunspaceTabViewModel runspace &&
            ReferenceEquals(TraceCaptureGrid.ItemsSource, runspace.TraceCaptures) &&
            !ReferenceEquals(TraceCaptureGrid.SelectedItem, runspace.SelectedTraceCapture))
        {
            TraceCaptureGrid.SetCurrentValue(DataGrid.SelectedItemProperty, runspace.SelectedTraceCapture);
        }
    }

    private void OnTraceCaptureChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Clearing a grid while attaching another runspace must not clear either runspace's saved selection.
        if (DataContext is RunspaceTabViewModel runspace && TraceCaptureGrid.SelectedItem is TracepointHitViewModel capture &&
            ReferenceEquals(TraceCaptureGrid.ItemsSource, runspace.TraceCaptures) && runspace.TraceCaptures.Contains(capture))
        {
            runspace.SelectedTraceCapture = capture;
        }
    }

    private void OnTraceLayoutSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 570;
        if (wide == _isWide)
        {
            return;
        }

        _isWide = wide;
        TraceCaptureLayout.ColumnDefinitions = new ColumnDefinitions(wide ? "6*,6,5*" : "*");
        TraceCaptureLayout.RowDefinitions = new RowDefinitions(wide ? "*" : "*,6,*");
        Grid.SetRow(TraceCaptureSplitter, wide ? 0 : 1);
        Grid.SetColumn(TraceCaptureSplitter, wide ? 1 : 0);
        TraceCaptureSplitter.ResizeDirection = wide ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        Grid.SetRow(TraceCaptureDetails, wide ? 0 : 2);
        Grid.SetColumn(TraceCaptureDetails, wide ? 2 : 0);
        if (wide)
        {
            TraceCaptureLayout.ColumnDefinitions[0].MinWidth = 225;
            TraceCaptureLayout.ColumnDefinitions[2].MinWidth = 225;
        }
    }

    private async void OnTraceGoToSource(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RunspaceTabViewModel { SelectedTraceCapture: { CanNavigate: true } capture } runspace &&
            this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel owner)
        {
            await owner.NavigateTraceSourceAsync(runspace, capture);
        }
    }
}
