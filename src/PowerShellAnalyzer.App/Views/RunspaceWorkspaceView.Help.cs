using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void ConfigureHelpKeyboard()
    {
        HelpQueryBox.AddHandler(KeyDownEvent, OnHelpQueryKeyDown, RoutingStrategies.Tunnel);
        HelpTopicsFilterBox.AddHandler(KeyDownEvent, OnHelpTopicsKeyDown, RoutingStrategies.Tunnel);
        HelpTopicsList.AddHandler(KeyDownEvent, OnHelpTopicsKeyDown, RoutingStrategies.Tunnel);
        HelpToolbar.SizeChanged += (_, e) => ReflowHelpToolbar(e.NewSize.Width);
    }

    private bool _compactHelpToolbar;
    private void ReflowHelpToolbar(double width)
    {
        var compact = width < 420;
        if (_compactHelpToolbar == compact) return;
        _compactHelpToolbar = compact;
        HelpToolbar.RowSpacing = compact ? 4 : 0;
        foreach (var box in new[] { HelpQueryBox, HelpTopicsFilterBox })
        {
            Grid.SetColumn(box, compact ? 0 : 3);
            Grid.SetColumnSpan(box, compact ? 5 : 1);
            Grid.SetRow(box, compact ? 1 : 0);
        }
        foreach (var action in new[] { HelpLoadButton, HelpOpenTopicButton })
        {
            Grid.SetColumn(action, compact ? 5 : 4);
            Grid.SetRow(action, compact ? 1 : 0);
        }
    }

    private void OnHelpTopicsClick(object? sender, RoutedEventArgs e)
    {
        var runspace = _trackedRunspace;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_trackedRunspace, runspace) && HelpTopicsFilterBox.IsEffectivelyVisible)
                HelpTopicsFilterBox.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void OnHelpQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Enter, KeyModifiers: KeyModifiers.None } || _viewModel is not { } vm ||
            !vm.LoadHelpCommand.CanExecute(null)) return;
        e.Handled = true;
        vm.LoadHelpCommand.Execute(null);
    }

    private void OnHelpTopicsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Down && ReferenceEquals(sender, HelpTopicsFilterBox) && HelpTopicsList.SelectedItem is { } selected)
        {
            HelpTopicsList.ScrollIntoView(selected);
            (HelpTopicsList.ContainerFromItem(selected) ?? (Control)HelpTopicsList).Focus(NavigationMethod.Tab);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _trackedRunspace?.HelpBrowser.SelectedTopic is { } topic)
        {
            OpenHelpTopic(topic);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel?.ToggleHelpTopicsCommand is { } toggle && toggle.CanExecute("toggle"))
        {
            e.Handled = true;
            toggle.Execute("toggle");
            HelpTopicsButton.Focus(NavigationMethod.Tab);
        }
    }

    private void OnHelpTopicDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual visual && (visual as ListBoxItem ?? visual.FindAncestorOfType<ListBoxItem>())?.DataContext is HelpTopic topic)
            OpenHelpTopic(topic);
    }

    private void OpenHelpTopic(HelpTopic topic)
    {
        if (_viewModel?.OpenHelpTopicCommand is { } command && command.CanExecute(topic)) command.Execute(topic);
    }

    private string? _renderedHelpQuery;
    private void ResetHelpArticleScroll(bool force = false)
    {
        var query = _trackedRunspace?.HelpContent?.Query;
        if (!force && string.Equals(_renderedHelpQuery, query, StringComparison.OrdinalIgnoreCase)) return;
        _renderedHelpQuery = query;
        HelpArticleScrollViewer.Offset = default;
    }
}
