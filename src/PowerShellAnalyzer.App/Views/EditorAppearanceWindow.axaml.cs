using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class EditorAppearanceWindow : Window
{
    private static readonly ImmutableDictionary<EditorSyntaxElement, string> HighContrast =
        new Dictionary<EditorSyntaxElement, string>
        {
            [EditorSyntaxElement.Command] = "#FFF2A6", [EditorSyntaxElement.Keyword] = "#8FD7FF",
            [EditorSyntaxElement.String] = "#FFC299", [EditorSyntaxElement.Variable] = "#CBE8FF",
            [EditorSyntaxElement.Number] = "#DBF6AC", [EditorSyntaxElement.Comment] = "#A8CDA9",
            [EditorSyntaxElement.Region] = "#AEF1AC", [EditorSyntaxElement.Type] = "#81F4DF",
            [EditorSyntaxElement.Operator] = "#F9B9F2", [EditorSyntaxElement.Attribute] = "#FFE6B9",
            [EditorSyntaxElement.Boolean] = "#7EEBFF", [EditorSyntaxElement.Code] = "#FFFFFF"
        }.ToImmutableDictionary();

    private EditorAppearance _draft = EditorAppearance.Default;
    private bool _syncing;

    public EditorAppearanceWindow() : this(EditorAppearance.Default) { }

    internal EditorAppearanceWindow(EditorAppearance initial)
    {
        InitializeComponent();
        AppearanceElement.ItemsSource = Enum.GetValues<EditorSyntaxElement>();
        AppearanceElement.SelectedIndex = 0;
        AppearancePreview.Text = """
            #region @1 Inventory
            # Keep the original objects in the pipeline.
            function Get-WorkspaceSummary {
                [pscustomobject]@{
                    Name  = 'Build reports'
                    Count = 24
                    Ready = $true
                }
            }
            Get-WorkspaceSummary | Format-Table Name, Count, Ready
            #endregion
            """;
        SetDraft(initial);
        AppearanceElement.SelectionChanged += (_, _) => SyncColor();
        AppearanceFontSize.ValueChanged += (_, _) => UpdatePreview();
        AppearanceLineNumbers.IsCheckedChanged += (_, _) => UpdatePreview();
        AppearanceWordWrap.IsCheckedChanged += (_, _) => UpdatePreview();
        AppearanceStickyScopes.IsCheckedChanged += (_, _) => UpdatePreview();
        AppearanceColor.TextChanged += (_, _) => UpdatePreview();
        Opened += (_, _) => AppearanceFontSize.Focus();
    }

    private void SetDraft(EditorAppearance appearance)
    {
        _draft = appearance;
        _syncing = true;
        AppearanceFontSize.Value = appearance.FontSize;
        AppearanceLineNumbers.IsChecked = appearance.ShowLineNumbers;
        AppearanceWordWrap.IsChecked = appearance.WordWrap;
        AppearanceStickyScopes.IsChecked = appearance.ShowStickyScopes;
        _syncing = false;
        SyncColor();
    }

    private void SyncColor()
    {
        if (AppearanceElement.SelectedItem is not EditorSyntaxElement category) return;
        _syncing = true;
        AppearanceColor.Text = _draft.SyntaxColors.GetValueOrDefault(category) ?? DefaultColor(category);
        _syncing = false;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_syncing || AppearanceElement.SelectedItem is not EditorSyntaxElement category) return;
        var hex = AppearanceColor.Text?.ToUpperInvariant();
        var validColor = EditorAppearance.IsColor(hex);
        if (validColor)
        {
            var color = Color.Parse(hex!);
            var colors = hex == DefaultColor(category) ? _draft.SyntaxColors.Remove(category) :
                _draft.SyntaxColors.SetItem(category, hex!);
            _draft = _draft with { SyntaxColors = colors };
            AppearanceSwatch.Background = new SolidColorBrush(color);
            AppearanceColorFeedback.Text = HasLowContrast(color) ? "Low contrast on the editor background." : null;
        }
        else
        {
            AppearanceSwatch.Background = Brushes.Transparent;
            AppearanceColorFeedback.Text = "Enter a color as #RRGGBB.";
        }

        var fontSize = AppearanceFontSize.Value;
        var validSize = fontSize is >= EditorAppearance.MinFontSize and <= EditorAppearance.MaxFontSize;
        _draft = _draft with
        {
            FontSize = validSize ? (int)Math.Round(fontSize!.Value) : _draft.FontSize,
            ShowLineNumbers = AppearanceLineNumbers.IsChecked == true,
            WordWrap = AppearanceWordWrap.IsChecked == true,
            ShowStickyScopes = AppearanceStickyScopes.IsChecked == true
        };
        ApplyEditorAppearance.IsEnabled = validColor && validSize;
        AppearanceColorFeedback.IsVisible = AppearanceColorFeedback.Text is not null;
        ResetSyntaxColor.IsEnabled = !validColor || _draft.SyntaxColors.ContainsKey(category);
        DocumentEditorView.ConfigureAppearance(AppearancePreview, _draft);
    }

    private void OnResetColor(object? sender, RoutedEventArgs e)
    {
        if (AppearanceElement.SelectedItem is not EditorSyntaxElement category) return;
        _draft = _draft with { SyntaxColors = _draft.SyntaxColors.Remove(category) };
        SyncColor();
    }

    private void OnContrastColors(object? sender, RoutedEventArgs e) => SetDraft(_draft with { SyntaxColors = HighContrast });
    private void OnRestoreDefaults(object? sender, RoutedEventArgs e) => SetDraft(EditorAppearance.Default);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        UpdatePreview();
        if (ApplyEditorAppearance.IsEnabled) Close(_draft);
    }

    private static string DefaultColor(EditorSyntaxElement category)
    {
        if (PowerShellSyntaxHighlighting.GetDefinition().GetNamedColor(category.ToString())?.Foreground?.GetBrush(null)
            is not ISolidColorBrush { Color: var color }) return "#E2E8F0";
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static bool HasLowContrast(Color foreground) =>
        (Luminance(foreground) + 0.05) / (Luminance(Color.FromRgb(20, 27, 45)) + 0.05) < 4.5;

    private static double Luminance(Color color) =>
        0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte value)
    {
        var ratio = value / 255.0;
        return ratio <= 0.04045 ? ratio / 12.92 : Math.Pow((ratio + 0.055) / 1.055, 2.4);
    }
}
