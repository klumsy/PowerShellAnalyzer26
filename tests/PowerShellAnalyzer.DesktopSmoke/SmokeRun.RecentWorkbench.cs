using Avalonia;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyRecentWorkbenchAsync(MainWindow window, MainWindowViewModel model, RunspaceTabViewModel runspace,
        Func<string, int, Task> submit)
    {
        Stage("Complete conditional output without importing its module");
        var module = Path.Combine(scratch, "Station.psm1");
        await File.WriteAllTextAsync(module, """
            function Get-PsaNativeStation {
                param([string]$Site)
                if ($Site -eq 'Ridge') {
                    return [pscustomobject]@{ Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 42; Cold = $true }) } }
                } elseif (-not $Site) {
                    return
                }
                [pscustomobject]@{ Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 19; Wet = $true }) } }
            }
            """);
        const string prefix = "Import-Module -Name \"$PSScriptRoot/Station.psm1\"\n" +
            "$station = Get-PsaNativeStation -Site Harbor\n$station.Survey.Metrics[0].";
        const string suffix = " # preserve this note";
        var draftPath = Path.Combine(scratch, "StationReview.ps1");
        await File.WriteAllTextAsync(draftPath, prefix + "SigTypo" + suffix);
        await model.OpenDocumentFromPathAsync(draftPath);
        var draft = model.SelectedDocument!;
        var editorView = window.GetVisualDescendants().OfType<DocumentEditorView>().Single(view => view.IsEffectivelyVisible);
        var editor = FindByName<TextEditor>(editorView, "Editor");
        editorView.FocusEditor();
        editor.CaretOffset = prefix.Length + 3;
        var beforeCompletion = runspace.LatestExecutionRequestId;
        Press(editor.TextArea, Key.Space, PhysicalKey.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => editorView.IsCompletionWindowOpen && editorView.VisibleCompletionItems.SequenceEqual(["SignalDb"]));
        await CaptureAsync(window, "native-conditional-output-intellisense.png");
        Press(editor.TextArea, Key.Tab, PhysicalKey.Tab);
        await WaitUntilAsync(() => draft.Text == prefix + "SignalDb" + suffix && !editorView.IsCompletionWindowOpen);
        Require(runspace.LatestExecutionRequestId == beforeCompletion && File.ReadAllText(draftPath) == prefix + "SigTypo" + suffix,
            "Completion started a command or wrote the source file.");
        _report["ConditionalOutput"] = new { Property = "Survey.Metrics[0].SignalDb", Module = "Station.psm1", Submitted = false };

        Stage("Pin and reorder document tabs without moving the active draft");
        var viewport = FindByName<ScrollViewer>(window, "DocumentTabViewport");
        var pin = model.Documents.First(document => document.SourcePath != draftPath && document.SourcePath is not null);
        await WaitUntilAsync(() => viewport.GetVisualDescendants().OfType<TabItem>().Any(tab => ReferenceEquals(tab.DataContext, pin)));
        var pinHeader = viewport.GetVisualDescendants().OfType<TabItem>().Single(tab => ReferenceEquals(tab.DataContext, pin));
        Require(pinHeader.Focus(), "Could not focus the pinned-tab target.");
        Press(pinHeader, Key.F10, PhysicalKey.F10, KeyModifiers.Shift);
        pinHeader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.F10, PhysicalKey = PhysicalKey.F10 });
        await WaitUntilAsync(() => pinHeader.ContextMenu?.IsOpen == true);
        var pinAction = pinHeader.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Pin Tab"));
        pinAction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await WaitUntilAsync(() => pin.IsPinned && ReferenceEquals(model.Documents[0], pin));
        var draftIndex = model.Documents.IndexOf(draft);
        var draftHeader = viewport.GetVisualDescendants().OfType<TabItem>().Single(tab => ReferenceEquals(tab.DataContext, draft));
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Press(draftHeader, Key.PageUp, PhysicalKey.PageUp, primary | KeyModifiers.Shift);
        await WaitUntilAsync(() => model.Documents.IndexOf(draft) == draftIndex - 1 && ReferenceEquals(model.SelectedDocument, draft));
        Require(editor.Text == prefix + "SignalDb" + suffix, "Tab arrangement changed the source buffer.");
        await CaptureAsync(window, "native-pinned-document-tabs.png");
        _report["DocumentTabs"] = new { Pinned = pin.Title, Active = draft.Title, MovedFrom = draftIndex, MovedTo = draftIndex - 1 };

        Stage("Check compact Properties alignment on the native desktop");
        window.Width = 900;
        window.SetInspectorPaneWidth(240);
        var target = FindByName<ComboBox>(window, "InspectorTargetPicker");
        var filter = FindByName<TextBox>(window, "InspectorPropertyFilter");
        await WaitUntilAsync(() => target.Bounds.Width > 150 && filter.Bounds.Width > 150 && window.Bounds.Width <= 901);
        var widthDifference = Math.Abs(target.Bounds.Width - filter.Bounds.Width);
        var leftDifference = Math.Abs(target.TranslatePoint(default, window)!.Value.X - filter.TranslatePoint(default, window)!.Value.X);
        Require(widthDifference <= 1 && leftDifference <= 1, "The compact Properties picker and filter have different edges.");
        _report["InspectorAlignment"] = new
        {
            WidthDifferenceDip = widthDifference, LeftDifferenceDip = leftDifference, Width = window.Bounds.Width, Scale = window.RenderScaling
        };

        Stage("Recall older commands in the native REPL without submitting");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        await submit("'station history ridge'", 1);
        await submit("'station history harbor'", 1);
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        var beforeRecall = runspace.LatestExecutionRequestId;
        const string unsent = "Select-Object -First 2";
        Peer<IValueProvider>(input).SetValue(unsent);
        input.CaretIndex = 8;
        input.Focus();
        Press(input, Key.R, PhysicalKey.R, KeyModifiers.Control);
        var query = FindByName<TextBox>(window, "QuickHistoryQuery");
        Peer<IValueProvider>(query).SetValue("station history");
        var preview = FindByName<TextBlock>(window, "QuickHistoryPreview");
        await WaitUntilAsync(() => query.IsFocused && preview.Text == "'station history harbor'");
        Press(query, Key.R, PhysicalKey.R, KeyModifiers.Control);
        await WaitUntilAsync(() => preview.Text == "'station history ridge'");
        await CaptureAsync(window, "native-quick-command-history.png");
        Press(query, Key.Enter, PhysicalKey.Enter);
        await WaitUntilAsync(() => input.IsFocused && input.Text == "'station history ridge'", () =>
            $"Recall input: '{input.Text}', owner text: '{runspace.CommandText}', visible: {input.IsEffectivelyVisible}, focus: {input.IsFocused}; " +
            $"quick history visible: {query.IsEffectivelyVisible}, focus: {(window.FocusManager?.GetFocusedElement() as Control)?.Name}.");
        Press(input, Key.Enter, PhysicalKey.Enter);
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter, PhysicalKey = PhysicalKey.Enter });
        Require(runspace.LatestExecutionRequestId == beforeRecall, "A repeating Enter submitted a recalled command.");
        Press(input, Key.Down, PhysicalKey.ArrowDown);
        Press(input, Key.Down, PhysicalKey.ArrowDown);
        Require(input.Text == unsent && input.CaretIndex == 8, "History recall did not restore the original draft and caret.");
        _report["QuickHistory"] = new { Recalled = "station history ridge", DraftRestored = true, Submitted = false };

        await VerifyRecentEditingToolsAsync(window, model, runspace);
        await VerifySearchableHostChoicesAsync(window, model, runspace);
        if (OperatingSystem.IsWindows()) await VerifyWindowsFolderSearchAsync(window, model);
        await VerifyWorkbenchProvidersAsync(model, runspace);
        await VerifyMountedProviderAddressAsync(window, model, runspace, submit);
        await VerifyWorkbenchHtmlAsync(window, model, runspace, submit);
    }

    private async Task VerifySearchableHostChoicesAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        Stage("Filter a 512-choice PowerShell prompt and keep hidden selections");
        owner.SelectedRunspace = runspace;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        Peer<IValueProvider>(input).SetValue("""
            $options = [System.Management.Automation.Host.ChoiceDescription[]]@(
                foreach ($i in 1..512) {
                    $helpText = if ($i -eq 512) { 'Outer relay commissioning' } else { 'Routine survey' }
                    [System.Management.Automation.Host.ChoiceDescription]::new(('Station {0:D3}' -f $i), $helpText)
                }
            )
            $reply = @($Host.UI.PromptForChoice('Station survey', 'Choose stations.', $options, [int[]](3,0)))
            'picked:' + ($reply -join ',')
            """);
        Invoke(FindById<Button>(window, "PsaConsoleRun"));
        await WaitUntilAsync(() => runspace.PendingHostPrompt?.Choices.Count == 512 &&
            window.GetVisualDescendants().OfType<TextBox>().Any(control => control.Name == "HostChoiceSearchQuery" && control.IsEffectivelyVisible));
        var search = FindByName<TextBox>(window, "HostChoiceSearchQuery");
        var list = FindByName<ListBox>(window, "HostChoiceSearchResults");
        var count = FindByName<TextBlock>(window, "HostChoiceSearchStatus");
        await WaitUntilAsync(() => search.IsFocused && list.Items.Count == 512 &&
            list.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.Bounds.Height > 0));
        var realized = list.GetVisualDescendants().OfType<ListBoxItem>().Count();
        Require(realized < 32, "The choice picker realized the entire list.");
        Peer<IValueProvider>(search).SetValue("outer relay");
        await WaitUntilAsync(() => list.Items.Count == 1 && count.Text == "2 picked / 2 hidden");
        Press(search, Key.Down, PhysicalKey.ArrowDown);
        await WaitUntilAsync(() => list.IsKeyboardFocusWithin);
        Press((InputElement)window.FocusManager!.GetFocusedElement()!, Key.Space, PhysicalKey.Space);
        await WaitUntilAsync(() => count.Text == "3 picked / 2 hidden");
        Require(runspace.IsBusy && runspace.PendingHostPrompt is not null, "Filtering or choosing submitted the prompt.");
        await CaptureAsync(window, "native-searchable-host-choices.png");
        Press((InputElement)window.FocusManager.GetFocusedElement()!, Key.Enter, PhysicalKey.Enter, KeyModifiers.Control);
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("picked:3,0,511"));
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter, PhysicalKey = PhysicalKey.Enter });
        _report["SearchableHostChoices"] = new { Choices = 512, Realized = realized, HiddenRetained = 2, Reply = new[] { 3, 0, 511 } };
    }

    private async Task VerifyWorkbenchProvidersAsync(MainWindowViewModel model, RunspaceTabViewModel runspace)
    {
        Stage("Expand stock Environment and Registry provider drives");
        const string variable = "PSA_NATIVE_WORKBENCH_TEST_FIXTURE";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "synthetic workbench fixture");
        try
        {
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            await model.RefreshProvidersCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => runspace.ProviderTreeSource is not null && runspace.ProviderItems.Any(node => node.Name == "Env"));
            var env = runspace.ProviderItems.Single(node => node.Name == "Env");
            var source = runspace.ProviderTreeSource!;
            source.Expand(new IndexPath(runspace.ProviderItems.IndexOf(env)));
            await WaitUntilAsync(() => env.HasLoadedChildren && env.Children.Any(node => node.Name == variable),
                () => $"Environment fixture was not loaded: {env.LoadStateText}");
            var leaf = env.Children.Single(node => node.Name == variable);
            source.RowSelection!.SelectedIndex = new IndexPath(runspace.ProviderItems.IndexOf(env), env.Children.IndexOf(leaf));
            await WaitUntilAsync(() => ReferenceEquals(runspace.SelectedProvider, leaf) && runspace.ProviderProperties.Count > 0);
            Require(runspace.ProviderProperties.All(property => property.Name != "Value"), "Provider browsing revealed an environment value.");
            var registry = OperatingSystem.IsWindows();
            if (registry)
            {
                var hkcu = runspace.ProviderItems.Single(node => node is { Name: "HKCU", ProviderName: "Registry" });
                source.Expand(new IndexPath(runspace.ProviderItems.IndexOf(hkcu)));
                await WaitUntilAsync(() => hkcu.HasLoadedChildren && hkcu.Children.Any(IsSoftware),
                    () => $"Registry Software container was not loaded: {hkcu.LoadStateText}");
                var software = hkcu.Children.Single(IsSoftware);
                Require(string.Equals(software.LocationPath, @"HKCU:\Software", StringComparison.OrdinalIgnoreCase),
                    "Registry browsing did not preserve the named drive.");
                source.Expand(new IndexPath(runspace.ProviderItems.IndexOf(hkcu), hkcu.Children.IndexOf(software)));
                await WaitUntilAsync(() => software.HasLoadedChildren && software.Children.All(node => !node.Name.Contains('\\')),
                    () => $"Nested Registry labels or enumeration failed: {software.LoadStateText}");
            }
            _report["ProviderExpansion"] = new { EnvironmentLoaded = true, EnvironmentValueRedacted = true, WindowsRegistryLoaded = registry };
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }

        static bool IsSoftware(ProviderItemViewModel node) => node.IsContainer && node.Name.Equals("Software", StringComparison.OrdinalIgnoreCase);
    }

    private async Task VerifyMountedProviderAddressAsync(MainWindow window, MainWindowViewModel owner,
        RunspaceTabViewModel runspace, Func<string, int, Task> submit)
    {
        Stage("Reveal a literal file inside the named provider drive");
        owner.SelectedRunspace = runspace;
        var mountPath = Directory.CreateDirectory(Path.Combine(scratch, "Survey mount")).FullName;
        var remote = Directory.CreateDirectory(Path.Combine(mountPath, "Ridge [North]'", "Calibration")).FullName;
        var file = Path.Combine(remote, "Beacon [1].ps1");
        await File.WriteAllTextAsync(file, "# named provider drive fixture");
        Directory.CreateDirectory(Path.Combine(mountPath, "Unopened sibling", "Archive"));
        var quotedRoot = "'" + mountPath.Replace("'", "''", StringComparison.Ordinal) + "'";
        await submit($"New-PSDrive -Name PsaNativeSurvey -PSProvider FileSystem -Root {quotedRoot} -Scope Global | Out-Null; " +
            $"New-PSDrive -Name PsaNativeAlternate -PSProvider FileSystem -Root {quotedRoot} -Scope Global | Out-Null; 'mounted'", 1);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await owner.RefreshProvidersCommand.ExecuteAsync(null);
        var source = runspace.ProviderTreeSource!;
        var mount = source.Items.Single(item => item.Name == "PsaNativeSurvey");
        var alternate = source.Items.Single(item => item.Name == "PsaNativeAlternate");
        var rootCount = source.Items.Count();
        var location = runspace.CurrentLocationPath;
        var execution = runspace.LatestExecutionRequestId;
        var input = FindByName<TextBox>(window, "ProviderAddressBox");
        await WaitUntilAsync(() => runspace.CanBrowseProviderAddress && input.IsEffectivelyVisible);
        Require(input.Focus(), "The provider address could not be focused.");
        Peer<IValueProvider>(input).SetValue("PsaNativeSurvey:/Ridge [North]'/Calibration/Beacon [1].ps1");
        Press(input, Key.Enter, PhysicalKey.Enter);
        await WaitUntilAsync(() => runspace.SelectedProvider?.DisplayPath == file, () =>
            $"The drive did not select the exact file: {runspace.ProviderAddressError ?? runspace.ProviderAddress}");
        var selected = source.RowSelection!.SelectedIndex;
        Require(selected.Count == 4 && source.TryGetModelAt(selected.Slice(0, 1), out var owningMount) && ReferenceEquals(owningMount, mount) &&
            source.Items.Count() == rootCount && runspace.ProviderAddressRoot is null && !alternate.IsExpanded &&
            !mount.Children.Single(child => child.Name == "Unopened sibling").HasLoadedChildren &&
            runspace.CurrentLocationPath == location && runspace.LatestExecutionRequestId == execution,
            "The address did not keep its exact owning mount, disclosure or runspace state.");
        var grid = FindByName<TreeDataGrid>(window, "ProviderTreeGrid");
        var rowIndex = source.Rows.ModelIndexToRowIndex(selected);
        await WaitUntilAsync(() => grid.TryGetRow(rowIndex) is { } row &&
            row.FindAncestorOfType<ScrollContentPresenter>() is { } viewport &&
            row.TranslatePoint(default, viewport) is { Y: >= -1 } position &&
            position.Y + row.Bounds.Height <= viewport.Bounds.Height + 1,
            () => "The revealed provider row was not fully visible.");
        await CaptureAsync(window, "native-mounted-provider-address.png");
        _report["MountedProviderAddress"] = new { Mount = mount.Name, PathDepth = selected.Count, File = Path.GetFileName(file),
            OpenedOnlyAncestors = true, CurrentLocationRetained = true };
    }

    private async Task VerifyWorkbenchHtmlAsync(MainWindow window, MainWindowViewModel model, RunspaceTabViewModel first,
        Func<string, int, Task> submit)
    {
        Stage("Render replacement and per-runspace HTML on the native backend");
        await RenderAsync(first, "Harbor 42");
        await RenderAsync(first, "Harbor updated 43");
        await model.NewRunspaceCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => model.SelectedRunspace is { } active && !ReferenceEquals(active, first) && !active.IsBusy);
        var second = model.SelectedRunspace!;
        await RenderAsync(second, "Ridge 19");
        model.SelectedRunspace = first;
        Require(first.SelectedWorkspaceTab == RunspaceWorkspaceTab.Html, "The first runspace lost its HTML tab on switch.");
        await AssertRenderedHtmlAsync(window, "Harbor updated 43");
        model.SelectedRunspace = second;
        await AssertRenderedHtmlAsync(window, "Ridge 19");
        _report["HtmlRunspaces"] = new[] { "Harbor 42", "Harbor updated 43", "Ridge 19" };

        async Task RenderAsync(RunspaceTabViewModel owner, string signature)
        {
            await submit($"'<h1 id=\"psa-native-reading\">{signature}</h1>' | Out-PSAHtml", 1);
            await WaitUntilAsync(() => owner.HtmlDocumentContent.Contains(signature, StringComparison.Ordinal));
            owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
            await AssertRenderedHtmlAsync(window, signature);
        }
    }
}
