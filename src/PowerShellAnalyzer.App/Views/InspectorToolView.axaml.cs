using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView : UserControl
{
    public static readonly StyledProperty<double> NameColumnWidthProperty =
        AvaloniaProperty.Register<InspectorToolView, double>(nameof(NameColumnWidth), 120d);

    public InspectorToolView()
    {
        InitializeComponent();
    }

    public double NameColumnWidth
    {
        get => GetValue(NameColumnWidthProperty);
        set => SetValue(NameColumnWidthProperty, value);
    }

    private void OnInspectorPropertyGridHostSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        NameColumnWidth = Math.Round(Math.Min(e.NewSize.Width * 0.4d, 210d), MidpointRounding.AwayFromZero);
    }

    private void OnInspectorDetailsToggleIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (e.Source != InspectorDetailsToggle)
        {
            return;
        }

        // Invisible children do not collapse a star-sized row.
        InspectorLayoutGrid.RowDefinitions[3].Height = InspectorDetailsToggle.IsChecked == true
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
    }

    private void OnInspectorValueCellDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not PropertyEntryViewModel entry)
        {
            return;
        }

        entry.BeginEdit();

        Dispatcher.UIThread.Post(() =>
        {
            var editor = control.GetVisualDescendants().OfType<InputElement>()
                .FirstOrDefault(element => element.Focusable && element.IsVisible);
            editor?.Focus();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnInspectorTextEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox textBox && textBox.DataContext is PropertyEntryViewModel entry)
        {
            entry.CommitEditedText();
        }
    }

    private void OnInspectorTextEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.DataContext is not PropertyEntryViewModel entry)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            entry.CommitEditedText();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            entry.CancelEdit();
            e.Handled = true;
        }
    }
}
