using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandCompletionPopupUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommandDraftCompletesALiteralRecordWithoutSubmittingIt(bool conditional)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(window);
        var prefix = conditional
            ? "function Get-PsaDraftSignal { param([bool]$Ridge); " +
              "if ($Ridge) { return [pscustomobject]@{ Radio = @{ SignalDb = 42 }; RidgeOnly = $true } }; " +
              "[pscustomobject]@{ Radio = @{ SignalDb = 19 }; HarborOnly = $true } }; (Get-PsaDraftSignal -Ridge $false).Radio."
            : "$r = [pscustomobject]@{ Radio = [pscustomobject]@{ SignalDb = -44 } }; $r.Radio.";
        const string suffix = " | Out-Null # keep";
        SetDraft(commandBox, prefix + "SigTypo" + suffix, prefix.Length + 3);
        RequestCompletion(window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal("SignalDb", Assert.Single(runspace.CommandSuggestions).CompletionText);
        if (conditional)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "conditional-record-repl-intellisense.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => commandBox.Text == prefix + "SignalDb" + suffix);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task PopupStaysInsideTheCommandBoxWhenTheInspectorChangesWidth()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1080;
        window.Height = 840;
        window.SetSidebarPaneWidth(220);
        window.SetInspectorPaneWidth(240);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(window);
        var prefix = "'" + new string('x', 49) + "'; [string]::";
        const string member = "IsNullOr";
        const string suffix = " # keep";
        var draft = prefix + member + suffix;
        SetDraft(commandBox, draft, prefix.Length + member.Length);
        RequestCompletion(window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && popup.Child!.Bounds.Height > 0);

        var viewport = GetWindowBounds(commandBox, window);
        Assert.True(viewport.Width > 350);
        var presenter = UiTestHost.FindRequiredDescendant<TextPresenter>(commandBox);
        var caret = presenter.TranslatePoint(presenter.TextLayout.HitTestTextPosition(commandBox.CaretIndex).TopLeft, commandBox);
        Assert.True(caret!.Value.X + 320 > viewport.Width, "The fixture must require a horizontal adjustment.");
        AssertInsideCommandBox();

        var selection = runspace.SelectedCommandSuggestion;
        var originalLeft = GetWindowBounds(popup.Child!, window).Left;
        window.SetInspectorPaneWidth(280);
        await UiTestHost.WaitForAsync(() => commandBox.Bounds.Width < viewport.Width &&
            GetWindowBounds(popup.Child!, window).Left < originalLeft);
        AssertInsideCommandBox();
        Assert.Same(selection, runspace.SelectedCommandSuggestion);
        Assert.True(commandBox.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "command-completion-beside-inspector.png", shell.ContentRoot)));

        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(prefix + selection!.CompletionText + suffix, commandBox.Text);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        void AssertInsideCommandBox()
        {
            var box = GetWindowBounds(commandBox, window);
            var bounds = GetWindowBounds(popup.Child!, window);
            Assert.InRange(bounds.Width, 318, 320);
            Assert.True(bounds.Left >= box.Left && bounds.Right <= box.Right - 2,
                $"Popup {bounds} extends beyond command box {box}.");
        }
    }

    [AvaloniaTheory]
    [InlineData("::Now", false)]
    [InlineData(" ::Now", false)]
    [InlineData(" \t::Now", false)]
    [InlineData(" | Get-Member # keep", true)]
    public async Task TypingClosingTypeBracketOnlyOffersStaticMembersAtAnEmptySlot(string suffix, bool emptySlot)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        const string receiver = "[datetime]";
        var caret = receiver.Length;
        var draft = receiver + suffix;
        var native = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        var now = Assert.Single(native, item => item.CompletionText == "::Now");
        Assert.Equal(caret, now.ReplacementIndex);
        Assert.Equal(0, now.ReplacementLength);

        // Wait for the actual debounced refresh to settle, including the no-publication case.
        SetDraft(commandBox, receiver[..^1] + suffix, caret - 1);
        await UiTestHost.WaitForAsync(() => !vm.IsCommandCompletionRefreshPending);
        Assert.True(commandBox.IsFocused);
        shell.Window.KeyTextInput("]");
        Assert.Equal(draft, commandBox.Text);
        Assert.Equal(caret, commandBox.CaretIndex);
        Assert.Equal((draft, caret), (runspace.CommandText, runspace.CommandCaretIndex));
        Assert.True(vm.IsCommandCompletionRefreshPending);
        await UiTestHost.WaitForAsync(() => !vm.IsCommandCompletionRefreshPending);

        if (emptySlot)
        {
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            Assert.Equal(native.Select(item => item.CompletionText), runspace.CommandSuggestions.Select(item => item.CompletionText));
            for (var index = 0; native[index] != now; index++)
            {
                Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
            }
            Press(shell.Window, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(receiver + now.CompletionText + suffix, commandBox.Text);
            Assert.Equal(caret + now.CompletionText.Length, commandBox.CaretIndex);
            Assert.False(popup.IsOpen);
        }
        else
        {
            Assert.False(popup.IsOpen);
            Assert.Empty(runspace.CommandSuggestions);
            Assert.Equal(draft, commandBox.Text);
            Assert.Equal(caret, commandBox.CaretIndex);

            RequestCompletion(shell.Window);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            Assert.Contains(runspace.CommandSuggestions, item => item.CompletionText == now.CompletionText);
        }

        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task PopupAnchorsAtCaretWithoutMovingTranscriptAndFitsNarrowWindow()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (commandBox, popup) = GetCommandControls(shell.Window);
        var transcript = UiTestHost.FindRequiredDescendant<ListBox>(shell.Window, "TranscriptHistoryList");
        var documents = UiTestHost.FindRequiredDescendant<DocumentAreaView>(shell.Window);
        var transcriptBefore = GetWindowBounds(transcript, shell.Window);
        var documentsBefore = GetWindowBounds(documents, shell.Window);

        SetDraft(commandBox, "[string]::");
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && popup.Child!.Bounds.Height > 0);

        var commandBounds = GetWindowBounds(commandBox, shell.Window);
        var popupBounds = GetWindowBounds(popup.Child!, shell.Window);
        Assert.True(popup.IsUsingOverlayLayer);
        Assert.True(commandBox.IsFocused);
        Assert.NotNull(popup.PlacementRect);
        Assert.InRange(popup.PlacementRect.Value.X, 15, commandBounds.Width);
        Assert.InRange(popupBounds.X, commandBounds.X + 15, commandBounds.Right);
        Assert.InRange(popupBounds.Y, commandBounds.Bottom - 1, commandBounds.Bottom + 1);
        Assert.Equal(transcriptBefore, GetWindowBounds(transcript, shell.Window));
        Assert.Equal(documentsBefore, GetWindowBounds(documents, shell.Window));
        AssertPopupFits(popupBounds, shell.Window.ClientSize);

        var screenshotPath = await UiTestHost.CaptureAsync(shell.Window, "command-intellisense-popup.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshotPath));

        shell.Window.Width = 720;
        shell.Window.Height = 760;
        await UiTestHost.WaitForAsync(() => shell.Window.ClientSize.Width == 720 && popup.IsOpen);
        await UiTestHost.CaptureAsync(shell.Window, "command-intellisense-narrow.png", shell.ContentRoot);
        AssertPopupFits(GetWindowBounds(popup.Child!, shell.Window), shell.Window.ClientSize);

        Press(shell.Window, Key.Escape, PhysicalKey.Escape);
        Assert.False(popup.IsOpen);
        var narrowTranscript = GetWindowBounds(transcript, shell.Window);
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && popup.Child!.Bounds.Height > 0);
        Assert.Equal(narrowTranscript, GetWindowBounds(transcript, shell.Window));

        // Give the console all the vertical workbench space, leaving no room below its command bar.
        var workbench = Assert.IsType<Grid>(documents.GetVisualParent());
        documents.IsVisible = false;
        workbench.RowDefinitions[2].MinHeight = 0;
        workbench.RowDefinitions[2].Height = new GridLength(0);
        await UiTestHost.WaitForAsync(() =>
            GetWindowBounds(popup.Child!, shell.Window).Bottom <= GetWindowBounds(commandBox, shell.Window).Y + 1);
        AssertPopupFits(GetWindowBounds(popup.Child!, shell.Window), shell.Window.ClientSize);
    }

    [AvaloniaFact]
    public async Task ArrowSelectionAndEnterCompleteWithoutRunningThenClosedKeysUseHistoryAndExecution()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        runspace.AddCommandToHistory("'older'");
        runspace.AddCommandToHistory("'newer'");

        const string draft = "[string]::IsNullOr | Out-String";
        var caret = "[string]::IsNullOr".Length;
        SetDraft(commandBox, draft, caret);
        RequestCompletion(shell.Window);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(popup.Child!, "SuggestionList");
        await UiTestHost.WaitForAsync(() =>
            popup.IsOpen && runspace.CommandSuggestions.Count == 2 && list.ContainerFromIndex(0)?.Bounds.Height > 0);
        var first = runspace.CommandSuggestions[0];
        var second = runspace.CommandSuggestions[1];
        var row = UiTestHost.FindRequiredDescendant<CompletionCandidateRow>(list.ContainerFromIndex(0)!);
        var details = UiTestHost.FindRequiredDescendant<TextBlock>(popup.Child!, "CandidateDetails");
        Assert.Equal("Method", row.FindControl<TextBlock>("CandidateKind")!.Text);
        Assert.NotNull(row.FindControl<PathIcon>("CandidateIcon")!.Data);
        Assert.Same(first, list.SelectedItem);
        Assert.Contains("IsNullOrEmpty", details.Text);

        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(second, list.SelectedItem);
        Assert.Contains("IsNullOrWhiteSpace", details.Text);
        Assert.DoesNotContain("IsNullOrEmpty", details.Text);
        Assert.Equal(draft, commandBox.Text);
        Press(shell.Window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Same(first, list.SelectedItem);
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);

        Assert.False(popup.IsOpen);
        var expected = draft[..second.Item.ReplacementIndex] + second.CompletionText +
                       draft[(second.Item.ReplacementIndex + second.Item.ReplacementLength)..];
        Assert.Equal(expected, commandBox.Text);
        Assert.Equal(second.Item.ReplacementIndex + second.CompletionText.Length, commandBox.CaretIndex);
        Assert.Equal(expected, runspace.CommandText);
        Assert.Equal(commandBox.CaretIndex, runspace.CommandCaretIndex);
        Assert.True(commandBox.IsFocused);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        Press(shell.Window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal("'newer'", commandBox.Text);
        Press(shell.Window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal("'older'", commandBox.Text);
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("'newer'", commandBox.Text);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy && runspace.TranscriptBlocks.Any(block => block.CommandText == "'newer'"));
    }

    [AvaloniaFact]
    public async Task PageAndEdgeKeysNavigateTheVisibleCandidatesWithoutMovingTheDraftCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(window);
        const string prefix = "[string]::";
        const string suffix = " | Out-String";
        const string draft = prefix + suffix;
        SetDraft(commandBox, draft, prefix.Length);
        RequestCompletion(window);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(popup.Child!, "SuggestionList");
        await UiTestHost.WaitForAsync(() => popup.IsOpen && list.ItemCount > 10 && list.ContainerFromIndex(0)?.Bounds.Height > 0);
        var pane = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var viewport = pane.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
        Assert.InRange(pane.Viewport.Height, 20, 150);
        var pageSize = (int)Math.Ceiling(list.ItemCount * pane.Viewport.Height / pane.Extent.Height);
        Assert.InRange(pageSize, 2, list.ItemCount - 2);
        var originalOrder = runspace.CommandSuggestions.ToArray();

        Press(window, Key.PageDown, PhysicalKey.PageDown);
        Assert.Equal(pageSize, list.SelectedIndex);
        Assert.Same(originalOrder[pageSize], list.SelectedItem);
        Assert.Equal(draft, commandBox.Text);
        Assert.Equal(prefix.Length, commandBox.CaretIndex);
        Assert.True(commandBox.IsFocused);
        await UiTestHost.WaitForAsync(() => IsFullyVisible(pageSize));
        var returnSize = (int)Math.Ceiling(list.ItemCount * pane.Viewport.Height / pane.Extent.Height);
        Press(window, Key.PageUp, PhysicalKey.PageUp);
        Assert.Equal(Math.Max(0, pageSize - returnSize), list.SelectedIndex);
        Press(window, Key.End, PhysicalKey.End);
        Assert.Same(originalOrder[^1], list.SelectedItem);
        Assert.Equal(prefix.Length, commandBox.CaretIndex);
        Press(window, Key.Home, PhysicalKey.Home);
        Assert.Same(originalOrder[0], list.SelectedItem);
        Assert.Equal(prefix.Length, commandBox.CaretIndex);
        Press(window, Key.End, PhysicalKey.End);
        await UiTestHost.WaitForAsync(() => IsFullyVisible(list.ItemCount - 1) && pane.Offset.Y > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "command-completion-keyboard-page-700.png", shell.ContentRoot)));
        Assert.Equal(originalOrder, runspace.CommandSuggestions);

        var selected = originalOrder[^1];
        Press(window, Key.Enter, PhysicalKey.Enter);
        var expected = draft[..selected.ReplacementIndex] + selected.CompletionText + draft[(selected.ReplacementIndex + selected.ReplacementLength)..];
        Assert.Equal(expected, commandBox.Text);
        Assert.Equal(selected.ReplacementIndex + selected.CompletionText.Length, commandBox.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        Press(window, Key.Home, PhysicalKey.Home);
        Assert.Equal(0, commandBox.CaretIndex);
        Press(window, Key.End, PhysicalKey.End);
        Assert.Equal(expected.Length, commandBox.CaretIndex);

        bool IsFullyVisible(int index) => list.ContainerFromIndex(index) is { IsEffectivelyVisible: true, Bounds.Height: > 0 } row &&
            row.TranslatePoint(default, viewport) is { Y: var top } && top >= -0.5 && top + row.Bounds.Height <= viewport.Bounds.Height + 0.5;
    }

    [AvaloniaFact]
    public async Task LargeNativeResultSetPublishesOnceInItsOriginalOrder()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        runspace.CommandText = """
            function Get-PsaMany { param([string]$Name) $Name }
            Register-ArgumentCompleter -CommandName Get-PsaMany -ParameterName Name -ScriptBlock {
                1200..1 | ForEach-Object {
                    $name = 'node-{0:d4}' -f $_
                    [System.Management.Automation.CompletionResult]::new($name, $name, 'ParameterValue', $name)
                }
            }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

        const string prefix = "Get-PsaMany -Name no";
        const string suffix = " | Out-String # untouched";
        const string draft = prefix + suffix;
        var expected = await runspace.Session.CompleteAsync(draft, prefix.Length, TestContext.Current.CancellationToken);
        Assert.Equal(1200, expected.Count);

        var publishedCounts = new List<int>();
        void Observe()
        {
            if (runspace.CommandSuggestions.Count > 0) publishedCounts.Add(runspace.CommandSuggestions.Count);
        }
        runspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RunspaceTabViewModel.CommandSuggestions)) Observe();
        };
        if ((object)runspace.CommandSuggestions is INotifyCollectionChanged collection)
        {
            collection.CollectionChanged += (_, _) => Observe();
        }

        SetDraft(commandBox, draft, prefix.Length);
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Count == expected.Count);

        Assert.Equal([expected.Count], publishedCounts);
        Assert.Equal(expected, runspace.CommandSuggestions.Select(item => item.Item));
        Press(shell.Window, Key.End, PhysicalKey.End);
        var last = expected[^1];
        Assert.Equal(last, runspace.SelectedCommandSuggestion?.Item);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(draft[..last.ReplacementIndex] + last.CompletionText + draft[(last.ReplacementIndex + last.ReplacementLength)..], commandBox.Text);
        Assert.True(commandBox.IsFocused);
        Assert.False(popup.IsOpen);
    }

    [AvaloniaFact]
    public async Task ReplacingTheDraftDuringPublicationCannotSelectARetiredCandidate()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        var replaced = false;
        runspace.PropertyChanged += OnPropertyChanged;
        SetDraft(commandBox, "[string]::IsNullOr");
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => replaced && commandBox.Text == string.Empty);
        Assert.Empty(runspace.CommandSuggestions);
        Assert.Null(runspace.SelectedCommandSuggestion);
        Assert.Null(vm.ApplySelectedCommandSuggestion(commandBox.CaretIndex));
        Assert.False(popup.IsOpen);
        Assert.True(commandBox.IsFocused);

        void OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (!replaced && args.PropertyName == nameof(RunspaceTabViewModel.CommandSuggestions) && runspace.CommandSuggestions.Count > 0)
            {
                replaced = true;
                runspace.PropertyChanged -= OnPropertyChanged;
                commandBox.Text = string.Empty;
                commandBox.CaretIndex = 0;
            }
        }
    }

    [AvaloniaFact]
    public async Task LongCommandDetailsScrollWithoutCrowdingOutCandidates()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (commandBox, popup) = GetCommandControls(shell.Window);
        shell.Window.Width = 720;
        SetDraft(commandBox, "Get-Process");
        RequestCompletion(shell.Window);

        await UiTestHost.WaitForAsync(() => popup.IsOpen && popup.Child!.Bounds.Height > 0);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(popup.Child!, "SuggestionList");
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(popup.Child!);
        var scroller = details.FindControl<ScrollViewer>("DetailsScroller")!;
        var detailText = details.FindControl<TextBlock>("CandidateDetails")!;

        Assert.Contains("-InputObject", detailText.Text);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        Assert.InRange(details.Bounds.Height, 1, 64);
        Assert.True(list.ContainerFromIndex(0)?.Bounds.Height > 0);
        AssertPopupFits(GetWindowBounds(popup.Child!, shell.Window), shell.Window.ClientSize);
        Assert.True(commandBox.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "command-intellisense-details.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task EnterStillRunsWhenOnlyTheDefaultSuggestionIsHighlighted()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        const string draft = "Write-Output -InputObject 'entered'";
        SetDraft(commandBox, draft, "Write-Output -Input".Length);
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);

        Press(shell.Window, Key.Enter, PhysicalKey.Enter);

        await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
            runspace.TranscriptBlocks.Any(block => block.CommandText == draft) &&
            runspace.ConsoleTranscript.Contains("entered", StringComparison.Ordinal));
        Assert.False(popup.IsOpen);
    }

    [AvaloniaFact]
    public async Task ClickingSuggestionSelectsItWithoutTakingCommandFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        SetDraft(commandBox, "[string]::IsNullOr");
        RequestCompletion(shell.Window);
        var list = UiTestHost.FindRequiredDescendant<ListBox>(popup.Child!, "SuggestionList");
        await UiTestHost.WaitForAsync(() => popup.IsOpen && list.ContainerFromIndex(1)?.Bounds.Height > 0);
        var second = runspace.CommandSuggestions[1];
        var itemBounds = GetWindowBounds(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1)), shell.Window);
        shell.Window.MouseDown(itemBounds.Center, MouseButton.Left, RawInputModifiers.None);
        shell.Window.MouseUp(itemBounds.Center, MouseButton.Left, RawInputModifiers.None);

        Assert.True(commandBox.IsFocused);
        Assert.Same(second, list.SelectedItem);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal("[string]::" + second.CompletionText, commandBox.Text);
        Assert.False(popup.IsOpen);
    }

    [AvaloniaFact]
    public async Task EscapeSuppressesPendingSuggestionsUntilDraftChangesOrCompletionIsRequested()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell.Window);

        runspace.CommandText = "Start-Sleep -Seconds 30";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        const string draft = "[string]::IsNullOr";
        try
        {
            SetDraft(commandBox, draft);
            RequestCompletion(shell.Window);
            Assert.True(runspace.IsBusy);
            Assert.False(popup.IsOpen);
            Press(shell.Window, Key.Escape, PhysicalKey.Escape);
        }
        finally
        {
            await shell.ViewModel.StopCommand.ExecuteAsync(null);
        }

        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CommandSuggestions.Count == 2);
        Assert.False(popup.IsOpen);
        Assert.Equal(draft, commandBox.Text);
        Assert.True(commandBox.IsFocused);

        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Press(shell.Window, Key.Escape, PhysicalKey.Escape);
        Assert.False(popup.IsOpen);

        shell.Window.KeyTextInput("E");
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        const string completed = "[string]::IsNullOrEmpty(";
        Assert.Equal(completed, commandBox.Text);
        Assert.Equal(completed.Length, commandBox.CaretIndex);
        Assert.False(popup.IsOpen);
    }

    private static (TextBox CommandBox, Popup Popup) GetCommandControls(MainWindow window)
    {
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static Rect GetWindowBounds(Control control, Window window)
    {
        var origin = control.TranslatePoint(default, window);
        Assert.NotNull(origin);
        return new Rect(origin.Value, control.Bounds.Size);
    }

    private static void AssertPopupFits(Rect bounds, Size clientSize)
    {
        Assert.InRange(bounds.Width, 1, 320);
        Assert.InRange(bounds.Height, 1, 168);
        Assert.InRange(bounds.X, 0, clientSize.Width - bounds.Width);
        Assert.InRange(bounds.Y, 0, clientSize.Height - bounds.Height);
    }

    private static void SetDraft(TextBox commandBox, string text, int? caret = null)
    {
        commandBox.Focus();
        commandBox.Text = text;
        commandBox.CaretIndex = caret ?? text.Length;
    }

    private static void RequestCompletion(Window window) =>
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

    private static void Press(Window window, Key key, PhysicalKey physicalKey) =>
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
}
