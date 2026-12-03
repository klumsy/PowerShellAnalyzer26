using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyRecentEditingToolsAsync(MainWindow window, MainWindowViewModel model, RunspaceTabViewModel runspace)
    {
        Require(model.Snippets.Any(snippet => snippet.Name == "GetProcessGrid"), "The shipped snippet catalog was not loaded.");
        _report["BundledSnippets"] = model.Snippets.Count;
        Stage("Complete a nested source field inside foreach before execution");
        var modulePath = Path.Combine(scratch, "RelaySurvey.psm1");
        const string module = """
            function Get-PsaNativeRelaySurvey {
                [pscustomobject]@{ Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 42 }) } }
                [pscustomobject]@{ Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 19 }) } }
            }
            """;
        await File.WriteAllTextAsync(modulePath, module);
        const string prefix = """
            Import-Module -Name "$PSScriptRoot/RelaySurvey.psm1"
            $relays = @(Get-PsaNativeRelaySurvey)
            foreach ($relay in $relays) {
                if ($relay.Survey.Readings[0].
            """;
        const string suffix = " -ge 30) { $relay } # keep the filter\n}";
        var callerPath = Path.Combine(scratch, "RelayReview.ps1");
        var uncompleted = prefix + "SigTypo" + suffix;
        await File.WriteAllTextAsync(callerPath, uncompleted);
        await model.OpenDocumentFromPathAsync(callerPath);
        var caller = model.SelectedDocument!;
        var view = window.GetVisualDescendants().OfType<DocumentEditorView>().Single(control => control.IsEffectivelyVisible);
        var textEditor = FindByName<TextEditor>(view, "Editor");
        var execution = runspace.LatestExecutionRequestId;
        await RequestAsync("SignalDb");
        await CaptureAsync(window, "native-foreach-completion.png");
        await File.WriteAllTextAsync(modulePath, module.Replace("SignalDb", "SignalLevelDb", StringComparison.Ordinal));
        Press(textEditor.TextArea, Key.Tab, PhysicalKey.Tab);
        await WaitUntilAsync(() => !view.IsCompletionWindowOpen);
        Require(caller.Text == uncompleted, "A stale module field was inserted into the loop.");
        await RequestAsync("SignalLevelDb");
        Press(textEditor.TextArea, Key.Tab, PhysicalKey.Tab);
        await WaitUntilAsync(() => caller.Text == prefix + "SignalLevelDb" + suffix && !view.IsCompletionWindowOpen);
        Require(execution == runspace.LatestExecutionRequestId && File.ReadAllText(callerPath) == uncompleted,
            "Completion ran PowerShell or saved the draft.");
        _report["ForeachCompletion"] = new { Completed = "SignalLevelDb", StaleRejected = true, ScriptRan = false };

        await VerifyRegexReviewAsync(window, model);
        await VerifyHostKeyInputAsync(window, runspace);

        async Task RequestAsync(string expected)
        {
            Require(view.FocusEditor(), "The script editor could not receive focus.");
            textEditor.CaretOffset = prefix.Length + 3;
            Press(textEditor.TextArea, Key.Space, PhysicalKey.Space, KeyModifiers.Control);
            await WaitUntilAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.SequenceEqual([expected]),
                () => $"Expected {expected}; candidates: {string.Join(", ", view.VisibleCompletionItems)}");
        }
    }

    private async Task VerifyRegexReviewAsync(MainWindow owner, MainWindowViewModel model)
    {
        Stage("Review expanded regex replacements and undo without saving");
        var path = Path.Combine(scratch, "Routes.ps1");
        const string saved = "$routes = @('relay/east-042', 'relay/west-219')\r\n";
        const string original = saved + "# live draft: relay/north-501\n";
        const string changed = "$routes = @('east/042', 'west/219')\r\n# live draft: north/501\n";
        const string pattern = @"relay/(?<zone>[a-z]+)-(\d{3})";
        await File.WriteAllTextAsync(path, saved);
        await model.OpenDocumentFromPathAsync(path);
        var tab = model.SelectedDocument!;
        tab.Text = original;
        owner.FindControl<MenuItem>("FindInFilesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitUntilAsync(() => owner.OwnedWindows.OfType<WorkspaceTextSearchWindow>().Any(window => window.IsVisible));
        var search = owner.OwnedWindows.OfType<WorkspaceTextSearchWindow>().Single();
        var searchModel = (WorkspaceTextSearchViewModel)search.DataContext!;
        Peer<IValueProvider>(FindByName<TextBox>(search, "WorkspaceSearchQuery")).SetValue(pattern);
        FindByName<CheckBox>(search, "WorkspaceSearchRegex").IsChecked = true;
        Peer<IValueProvider>(FindByName<TextBox>(search, "WorkspaceSearchFiles")).SetValue("Routes.ps1");
        Peer<IInvokeProvider>(FindByName<Button>(search, "WorkspaceSearchButton")).Invoke();
        await WaitUntilAsync(() => searchModel.Matches.Count == 3, () => searchModel.Status);
        Require(searchModel.Matches.All(match => match.FromDraft && match.FullPath == path), "Find did not use the scoped live draft.");
        Peer<IInvokeProvider>(FindByName<Button>(search, "WorkspaceSearchReplaceButton")).Invoke();
        await WaitUntilAsync(() => owner.OwnedWindows.OfType<WorkspaceReplaceWindow>().Any(window => window.IsVisible));
        var review = owner.OwnedWindows.OfType<WorkspaceReplaceWindow>().Single();
        var reviewModel = (WorkspaceReplaceViewModel)review.DataContext!;
        Require(reviewModel.UseRegex && reviewModel.Query == pattern && reviewModel.FilePatterns == "Routes.ps1" && !reviewModel.CanApply,
            "A fresh regex and scope were not carried into the review.");
        Peer<IValueProvider>(FindByName<TextBox>(review, "ReplaceNewTextInput")).SetValue("${zone}/$1");
        Peer<IInvokeProvider>(FindByName<Button>(review, "ReviewWorkspaceReplaceButton")).Invoke();
        await WaitUntilAsync(() => reviewModel.CanApply, () => reviewModel.Status);
        var reviewed = reviewModel.Files.Single();
        Require(reviewed.Count == 3 && reviewed.Lines[^1].After == "# live draft: north/501", "The review did not show expanded substitutions.");
        await CaptureAsync(review, "native-regex-review.png");
        Peer<IInvokeProvider>(FindByName<Button>(review, "ApplyWorkspaceReplaceButton")).Invoke();
        await WaitUntilAsync(() => !review.IsVisible && model.HasWorkspaceReplacementUndo);
        Require(tab.Text == changed && File.ReadAllText(path) == saved, "Apply did not keep the exact edits in the draft.");
        model.UndoWorkspaceReplacement();
        Require(tab.Text == original && tab.IsDirty && File.ReadAllText(path) == saved, "Undo did not restore the exact dirty draft.");
        _report["RegexReview"] = new { Matches = 3, CaptureGroupsExpanded = true, Saved = false, Undo = true };
    }

    private async Task VerifyHostKeyInputAsync(MainWindow window, RunspaceTabViewModel runspace)
    {
        Stage("Return PowerShell KeyInfo to a focused key-up request");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        const string probe = "$key = $Host.UI.RawUI.ReadKey('IncludeKeyUp,NoEcho'); " +
            "\"$($key.VirtualKeyCode)/$([int]$key.Character)/$($key.KeyDown)\"";
        Peer<IValueProvider>(FindById<TextBox>(window, "PsaConsoleInput")).SetValue(probe);
        Peer<IInvokeProvider>(FindById<Button>(window, "PsaConsoleRun")).Invoke();
        await WaitUntilAsync(() => runspace.PendingHostPrompt?.Kind == HostPromptKind.RawKey);
        var card = FindByName<Border>(window, "HostRawKeyInput");
        await WaitUntilAsync(() => card.IsFocused);
        await CaptureAsync(window, "native-powershell-key-card.png");
        var request = runspace.PendingHostPrompt;
        card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Q, PhysicalKey = PhysicalKey.Q, KeySymbol = "q" });
        Require(ReferenceEquals(request, runspace.PendingHostPrompt), "KeyDown answered a key-up request.");
        card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Q, PhysicalKey = PhysicalKey.Q, KeySymbol = "q" });
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.ResultRows.SequenceEqual(["81/113/False"]));
        _report["HostKeyInput"] = new { KeyInfo = "81/113/False", NoEcho = true, Input = "Routed key events" };
    }
}
