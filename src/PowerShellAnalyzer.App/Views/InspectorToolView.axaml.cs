using System;
using Avalonia;
using Avalonia.Controls;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView : UserControl
{
    public InspectorToolView()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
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

        var proposedWidth = Math.Clamp((availableWidth - 10d) * 0.44d, 92d, 188d);
        InspectorPropertyGridSurface.NameWidth = Math.Round(proposedWidth, MidpointRounding.AwayFromZero);
    }
}
