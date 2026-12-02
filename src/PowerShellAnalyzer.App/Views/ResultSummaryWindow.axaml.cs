using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultSummaryWindow : Window
{
    private bool _copying;

    public ResultSummaryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => SummaryMeasure.Focus();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None } || SummaryMeasure.IsDropDownOpen) return;
            e.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    internal ResultSummaryWindow(ResultSummaryDraft draft) : this()
    {
        DataContext = draft;
        draft.PropertyChanged += OnDraftChanged;
        Closed += (_, _) => draft.PropertyChanged -= OnDraftChanged;
        UpdateColumns();

        void OnDraftChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ResultSummaryDraft.HasMeasure)) UpdateColumns();
        }
        void UpdateColumns()
        {
            foreach (var column in SummaryGrid.Columns.Skip(2)) column.IsVisible = draft.HasMeasure;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (_copying || DataContext is not ResultSummaryDraft draft || Clipboard is not { } clipboard) return;
        _copying = true;
        try
        {
            if (await draft.BuildCsvAsync() is { } csv && IsVisible && ReferenceEquals(DataContext, draft))
            {
                await clipboard.SetTextAsync(csv);
                if (IsVisible) SummaryNotice.SetCurrentValue(TextBlock.TextProperty, "Summary CSV copied. " + draft.Notice);
            }
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException)
        {
            if (IsVisible) SummaryNotice.SetCurrentValue(TextBlock.TextProperty, "Could not copy the summary to the clipboard.");
        }
        finally { _copying = false; }
    }
}
