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
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    public double NameColumnWidth
    {
        get => GetValue(NameColumnWidthProperty);
        set => SetValue(NameColumnWidthProperty, value);
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        InspectorPropertyGridHost.SizeChanged += OnInspectorPropertyGridHostSizeChanged;
        UpdateAdaptiveNameWidth();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        InspectorPropertyGridHost.SizeChanged -= OnInspectorPropertyGridHostSizeChanged;
    }

    private void OnInspectorPropertyGridHostSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateAdaptiveNameWidth();
    }

    private void UpdateAdaptiveNameWidth()
    {
        var availableWidth = InspectorPropertyGridHost.Bounds.Width;
        if (availableWidth <= 0)
        {
            return;
        }

        NameColumnWidth = Math.Round(Math.Clamp((availableWidth - 12d) * 0.36d, 96d, 210d), MidpointRounding.AwayFromZero);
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
