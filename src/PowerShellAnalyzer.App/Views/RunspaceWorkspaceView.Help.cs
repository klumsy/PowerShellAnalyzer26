using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void ConfigureHelpKeyboard()
    {
        ConfigureHelpFind();
        HelpQueryBox.AddHandler(KeyDownEvent, OnHelpQueryKeyDown, RoutingStrategies.Tunnel);
        HelpTopicsFilterBox.AddHandler(KeyDownEvent, OnHelpTopicsKeyDown, RoutingStrategies.Tunnel);
        HelpTopicsList.AddHandler(KeyDownEvent, OnHelpTopicsKeyDown, RoutingStrategies.Tunnel);
        HelpToolbar.SizeChanged += (_, e) => ReflowHelpToolbar(e.NewSize.Width);
        HelpArticleScrollViewer.ScrollChanged += OnHelpArticleScrolled;
        HelpArticleScrollViewer.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (HelpArticleScrollViewer.IsVisible) ResetHelpArticleScroll(force: true);
            else CloseHelpFind(restoreFocus: false);
        };
    }

    private bool _compactHelpToolbar;
    private void ReflowHelpToolbar(double width)
    {
        var compact = width < 480;
        if (_compactHelpToolbar == compact) return;
        _compactHelpToolbar = compact;
        HelpToolbar.RowSpacing = compact ? 4 : 0;
        HelpSectionsLabel.IsVisible = !compact;
        HelpSectionsIcon.IsVisible = compact;
        HelpOnlineLabel.IsVisible = HelpRefreshLabel.IsVisible = !compact;
        HelpOnlineIcon.IsVisible = HelpRefreshIcon.IsVisible = compact;
        foreach (var box in new[] { HelpQueryBox, HelpTopicsFilterBox })
        {
            Grid.SetColumn(box, compact ? 0 : 4);
            Grid.SetColumnSpan(box, compact ? 6 : 1);
            Grid.SetRow(box, compact ? 1 : 0);
        }
        foreach (var action in new[] { HelpLoadButton, HelpOpenTopicButton })
        {
            Grid.SetColumn(action, compact ? 6 : 5);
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

    private HelpContent? _renderedHelpArticle;
    private int _helpScrollRevision;
    private bool _restoringHelpScroll;

    private void ResetHelpArticleScroll(bool force = false)
    {
        var runspace = _trackedRunspace;
        var article = runspace?.HelpContent;
        if (!force && ReferenceEquals(_renderedHelpArticle, article)) return;
        CloseHelpFind(restoreFocus: false);
        _renderedHelpArticle = article;
        var revision = ++_helpScrollRevision;
        _restoringHelpScroll = true;
        HelpSectionsButton.Flyout?.Hide();
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _helpScrollRevision) return;
            if (HelpArticleScrollViewer.IsEffectivelyVisible)
            {
                ScrollHelpTo(article is null ? 0 : runspace!.HelpBrowser.ReadArticleOffset(article));
                if (GetDisplayedHelpArticle() is { } displayed && ReferenceEquals(displayed.Article, article))
                {
                    var index = displayed.Runspace.HelpBrowser.FindPendingParameterIndex(displayed.Article);
                    if (index >= 0 && HelpParameterItems.ContainerFromIndex(index) is { IsEffectivelyVisible: true } card &&
                        ReferenceEquals(card.DataContext, displayed.Article.Parameters[index]) &&
                        card.TranslatePoint(default, HelpArticleBody) is { } location)
                    {
                        ScrollHelpTo(location.Y - 4);
                        displayed.Runspace.HelpBrowser.RememberArticleOffset(displayed.Article, HelpArticleScrollViewer.Offset.Y);
                    }
                }
            }
            _restoringHelpScroll = false;
            RebuildHelpSectionsMenu();
        }, DispatcherPriority.Loaded);
    }

    private void OnHelpArticleScrolled(object? sender, ScrollChangedEventArgs e)
    {
        UpdateHelpFindViewport(resized: e.ViewportDelta != default);
        if (!_restoringHelpScroll && e.OffsetDelta.Y != 0 && e.ExtentDelta == default && e.ViewportDelta == default &&
            GetDisplayedHelpArticle() is { } displayed && ReferenceEquals(_renderedHelpArticle, displayed.Article))
            displayed.Runspace.HelpBrowser.RememberArticleOffset(displayed.Article, HelpArticleScrollViewer.Offset.Y);
    }

    private void ScrollHelpTo(double offset)
    {
        var maximum = Math.Max(0, HelpArticleScrollViewer.Extent.Height - HelpArticleScrollViewer.Viewport.Height);
        HelpArticleScrollViewer.Offset = new Vector(0, Math.Clamp(offset, 0, maximum));
    }

    private void RebuildHelpSectionsMenu()
    {
        if (GetDisplayedHelpArticle() is not { } displayed) return;
        // Populate before Avalonia creates the menu presenter on its first open.
        var flyout = new MenuFlyout();
        var revision = _helpScrollRevision;
        Add("Top of article", HelpArticleBody);
        for (var index = 0; index < displayed.Article.ConceptSections.Count && index < 64; index++)
        {
            if (ConceptHelpSections.ContainerFromIndex(index) is { } concept)
                Add(displayed.Article.ConceptSections[index].Heading, concept);
        }

        Add("Local topic text", LocalConceptHelpText);
        Add("Syntax", HelpSyntaxSection);
        Add("Description", HelpDescriptionSection);
        Add("Parameters", HelpParametersSection);
        Add("Examples", HelpExamplesSection);
        Add("Inputs", HelpInputsSection);
        Add("Outputs", HelpOutputsSection);
        Add("Notes", HelpNotesSection);
        Add("Related Links", HelpLinksSection);
        Add("Raw Help", HelpRawSection);
        HelpSectionsButton.Flyout = flyout;

        void Add(string title, Control target)
        {
            if (!target.IsEffectivelyVisible || string.IsNullOrWhiteSpace(title)) return;
            var item = new MenuItem { Header = title };
            item.Click += (_, _) =>
            {
                if (revision != _helpScrollRevision || !ReferenceEquals(HelpSectionsButton.Flyout, flyout) ||
                    GetDisplayedHelpArticle() is not { } current || !ReferenceEquals(current.Runspace, displayed.Runspace) ||
                    !ReferenceEquals(current.Article, displayed.Article) || !target.IsEffectivelyVisible ||
                    target.TranslatePoint(default, HelpArticleBody) is not { } location) return;

                ScrollHelpTo(Math.Max(0, location.Y - 4));
                current.Runspace.HelpBrowser.RememberArticleOffset(current.Article, HelpArticleScrollViewer.Offset.Y);
            };
            flyout.Items.Add(item);
        }
    }

    private async void OnHelpLocalTopicClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetRelatedHelpLink(sender) is { Link.TopicQuery: { } topic } action)
            await action.Owner.LoadHelpForQueryAsync(topic, activateHelpTab: false);
    }

    private async void OnHelpRelatedLinkClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetRelatedHelpLink(sender) is { Link.Uri: { } uri } action)
            await action.Owner.OpenHelpLinkCommand.ExecuteAsync(uri);
    }

    private (MainWindowViewModel Owner, HelpLink Link)? TryGetRelatedHelpLink(object? sender) =>
        sender is Control { IsEffectivelyVisible: true, DataContext: HelpLink link } &&
        GetDisplayedHelpArticle() is { } displayed &&
        displayed.Article.RelatedLinks.Any(row => ReferenceEquals(row, link)) ? (displayed.Owner, link) : null;

    private async void OnHelpCopyCodeClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetHelpCode(sender) is not { } action || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        try
        {
            await clipboard.SetTextAsync(action.Text);
            if (GetDisplayedHelpArticle() is { } current && ReferenceEquals(current.Runspace, action.Runspace) &&
                ReferenceEquals(current.Article, action.Article))
                action.Owner.StatusText = "Copied help code.";
        }
        catch (InvalidOperationException)
        {
            if (ReferenceEquals(action.Owner.SelectedRunspace, action.Runspace))
                action.Owner.StatusText = "Could not copy help code.";
        }
    }

    private void OnHelpOpenDraftClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetHelpCode(sender) is not { } action || TopLevel.GetTopLevel(this) is not MainWindow window ||
            action.Owner.CreateUntitledDraft(action.Runspace, action.Text) is not { } draft) return;
        action.Owner.StatusText = "Opened help code as an unsaved draft. Review it before running.";
        Dispatcher.UIThread.Post(() =>
        {
            if (window.IsVisible && ReferenceEquals(window.DataContext, action.Owner) &&
                ReferenceEquals(action.Owner.SelectedRunspace, action.Runspace) &&
                ReferenceEquals(action.Owner.SelectedDocument, draft))
                window.FindControl<DocumentAreaView>("DocumentArea")?.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private (MainWindowViewModel Owner, RunspaceTabViewModel Runspace, HelpContent Article, string Text)? TryGetHelpCode(object? sender)
    {
        if (sender is not Control { IsEffectivelyVisible: true } control || GetDisplayedHelpArticle() is not { } displayed)
            return null;

        var text = control.DataContext switch
        {
            HelpExample { HasCode: true } example when displayed.Article.Examples.Any(row => ReferenceEquals(row, example)) => example.Code,
            ConceptHelpBlock { IsCode: true } block when displayed.Article.ConceptSections.Any(section =>
                section.Blocks.Any(row => ReferenceEquals(row, block))) => block.Text,
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) ? null : (displayed.Owner, displayed.Runspace, displayed.Article, text);
    }

    private (MainWindowViewModel Owner, RunspaceTabViewModel Runspace, HelpContent Article)? GetDisplayedHelpArticle() =>
        _viewModel is { } owner && _trackedRunspace is
            { IsRetired: false, SelectedWorkspaceTab: RunspaceWorkspaceTab.Help, HelpBrowser.ShowArticle: true, HelpContent: { } article } runspace &&
        ReferenceEquals(owner.SelectedRunspace, runspace) && HelpArticleScrollViewer.IsEffectivelyVisible
            ? (owner, runspace, article) : null;
}
