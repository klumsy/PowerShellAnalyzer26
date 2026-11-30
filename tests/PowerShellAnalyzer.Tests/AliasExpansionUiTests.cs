using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class AliasExpansionUiTests
{
    private const string Alias = "psa-edit";
    private const string NotExpanded = "Alias not expanded. Use a bare command in the selected idle runspace.";

    [AvaloniaFact]
    public async Task EditMenuChoiceRestoresInFreshWorkbenchLifetimesWithoutChangingScriptOrReplExecution()
    {
        var profile = Directory.CreateTempSubdirectory("psa-alias-restart-");
        try
        {
            await using (var first = await UiTestHost.LaunchMainWindowAsync(profile.FullName))
            {
                Assert.False(GetAutoExpandToggle(first).IsChecked);
                Assert.False(Directory.Exists(Path.Combine(profile.FullName, "Editor")));
                await ClickAutoExpandToggleAsync(first);
                Assert.True(GetAutoExpandToggle(first).IsChecked);
                await CloseAsync(first);
            }

            await using (var second = await UiTestHost.LaunchMainWindowAsync(profile.FullName))
            {
                Assert.True(GetAutoExpandToggle(second).IsChecked);
                Assert.True(second.ViewModel.AutoExpandAliases);

                // Native execution must use the alias set within the input, not the existing editor lookup.
                await RunSetupAsync(second, "Set-Alias psa-edit Write-Output");
                await RunSetupAsync(second, "Set-Alias psa-edit Out-Null; psa-edit 'repl'");
                await RunSetupAsync(second, "Set-Alias psa-edit Write-Output");
                var doc = second.ViewModel.SelectedDocument!;
                var starterText = doc.Text;
                const string script = "Set-Alias psa-edit Out-Null\npsa-edit 'script'";
                doc.Text = script;
                await second.ViewModel.RunDocumentCommand.ExecuteAsync(null);
                var runspace = second.ViewModel.SelectedRunspace!;
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
                Assert.Equal("Completed with 0 outputs and 0 errors.", runspace.StatusText);
                Assert.Equal(script, doc.Text);

                await RunSetupAsync(second, "Set-Alias psa-edit Write-Output");
                var editor = SetDraft(second, Alias, "");
                second.Window.KeyTextInput(" ");
                await UiTestHost.WaitForAsync(() => editor.Text == "Write-Output ");
                doc.Text = starterText;
                doc.IsDirty = false;

                await ClickAutoExpandToggleAsync(second);
                Assert.False(GetAutoExpandToggle(second).IsChecked);
                await CloseAsync(second);
            }

            await using var third = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            Assert.False(GetAutoExpandToggle(third).IsChecked);
            Assert.False(third.ViewModel.AutoExpandAliases);
            await RunSetupAsync(third, "Set-Alias psa-edit Write-Output");
            var draft = SetDraft(third, Alias, "");
            third.Window.KeyTextInput(" ");
            Assert.False(GetEditorView(third).IsAliasExpansionPending);
            Assert.Equal(Alias + " ", draft.Text);
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ClosingWaitsForTheLatestChoiceWhenAnOlderWriteIsInFlight()
    {
        var profile = Directory.CreateTempSubdirectory("psa-alias-close-");
        var store = new GatedPreferenceStore();
        var token = TestContext.Current.CancellationToken;
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName,
                services => services.AddSingleton<IEditorAliasPreferenceStore>(store));
            try
            {
                await ClickAutoExpandToggleAsync(shell);
                await store.FirstWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                await ClickAutoExpandToggleAsync(shell);
                shell.Window.Close();
                Assert.True(shell.Window.IsVisible);

                store.AllowFirstWrite.TrySetResult();
                await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
                Assert.Equal("false", await File.ReadAllTextAsync(
                    Path.Combine(profile.FullName, "Editor", "auto-expand-aliases.json"), token));
            }
            finally
            {
                store.AllowFirstWrite.TrySetResult();
            }
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task CheckedEditMenuEnablesSpaceExpansionWithExactCaretAndIndependentUndo()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1160;
        shell.Window.Height = 780;
        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        var vm = shell.ViewModel;
        var document = vm.SelectedDocument!;
        var toggle = shell.Window.FindControl<MenuItem>("AutoExpandAliasesMenuItem")!;
        var menu = Assert.IsType<MenuItem>(toggle.Parent);
        Assert.False(vm.AutoExpandAliases);
        Assert.False(toggle.IsChecked);

        Click(menu);
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && toggle.Bounds.Height > 0);
        Click(toggle);
        Assert.True(vm.AutoExpandAliases);
        Assert.True(toggle.IsChecked);

        const string prefix = "# Preserve this comment and the argument below\r\nWrite-Output 'report' | ";
        const string suffix = " -InputObject 'kept' # retained\r\n";
        var editor = SetDraft(shell, prefix + "PSA-EDI", suffix);
        shell.Window.KeyTextInput("T");
        shell.Window.KeyTextInput(" ");
        const string expanded = prefix + "Write-Output " + suffix;
        await UiTestHost.WaitForAsync(() => document.Text == expanded);
        Assert.Equal(expanded, editor.Text);
        Assert.Equal(prefix.Length + "Write-Output ".Length, editor.CaretOffset);
        Assert.Equal(editor.CaretOffset, document.CaretOffset);
        Assert.Equal(0, editor.SelectionLength);
        Assert.True(editor.TextArea.IsFocused);
        Assert.True(document.IsDirty);
        Assert.Equal("Expanded PSA-EDIT to Write-Output.", vm.StatusText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-auto-expand-aliases.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
        Assert.Equal(prefix + "PSA-EDIT " + suffix, document.Text);
        Assert.Equal(prefix.Length + "PSA-EDIT ".Length, editor.CaretOffset);
        shell.Window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.Y, null);
        Assert.Equal(expanded, document.Text);
        Assert.Equal(prefix.Length + "Write-Output ".Length, editor.CaretOffset);

        Click(menu);
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && toggle.Bounds.Height > 0);
        var menuRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(toggle));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(menuRoot, "editor-auto-expand-aliases-menu.png", shell.ContentRoot)));
        Click(toggle);
        Assert.False(vm.AutoExpandAliases);
        editor = SetDraft(shell, Alias, "");
        shell.Window.KeyTextInput(" ");
        Assert.False(GetEditorView(shell).IsAliasExpansionPending);
        Assert.Equal(Alias + " ", editor.Text);
    }

    [AvaloniaFact]
    public async Task TypedSpaceUsesOnlyTheSelectedRunspacesLiveAliasesAndDoesNotRunTheTarget()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoExpandAliases = true;
        var first = vm.SelectedRunspace!;
        await RunSetupAsync(shell, """
            $global:aliasAutoCalls = 0
            function Test-PsaAliasAutoTarget { $global:aliasAutoCalls++ }
            Set-Alias psa-chain Test-PsaAliasAutoTarget
            Set-Alias psa-edit psa-chain
            """);
        await AssertSpaceAsync("Test-PsaAliasAutoTarget");
        await RunSetupAsync(shell, "if ($global:aliasAutoCalls -ne 0) { throw 'Alias target executed' }");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(first, vm.SelectedRunspace);
        await AssertSpaceAsync(Alias);
        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        await AssertSpaceAsync("Write-Output");
        await RunSetupAsync(shell, "Set-Alias psa-edit Out-String");
        await AssertSpaceAsync("Out-String");
        await RunSetupAsync(shell, "Remove-Item Alias:psa-edit");
        await AssertSpaceAsync(Alias);
        vm.SelectedRunspace = first;
        await AssertSpaceAsync("Test-PsaAliasAutoTarget");

        async Task AssertSpaceAsync(string expected)
        {
            var editor = SetDraft(shell, Alias, "");
            var view = GetEditorView(shell);
            shell.Window.KeyTextInput(" ");
            await UiTestHost.WaitForAsync(() => !view.IsAliasExpansionPending);
            Assert.Equal(expected + " ", editor.Text);
            Assert.Equal(expected.Length + 1, editor.CaretOffset);
        }
    }

    [AvaloniaFact]
    public async Task AutoExpansionDoesNotTouchOtherContextsOrGestures()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.ViewModel.AutoExpandAliases = true;
        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output; Set-Alias a Write-Output");
        foreach (var (before, after) in new[]
        {
            ("Write-Output psa-edit", ""), ("Write-Output -InputObject psa-edit", ""),
            ("# psa-edit", "\r\n"), ("<# psa-edit", " #>"), ("'psa-edit", "'"),
            ("\"psa-edit", "\""), ("@'\npsa-edit", "\n'@"), ("\"$(psa-edit", ")\""),
            ("./psa-edit", ""), ("Directory\\psa-edit", ""), ("psa-edit", ".ps1"),
            ("psa-edit", "Longer"), ("& psa-edit", ""), (". psa-edit", ""),
            ("function Test-PsaScope { psa-edit", " }"), ("if ($true) { psa-edit", " }"),
            ("a", ""), ("Write-Output 1 | FoReAcH", " { $_ }")
        })
        {
            var editor = SetDraft(shell, before, after);
            var view = GetEditorView(shell);
            shell.Window.KeyTextInput(" ");
            await UiTestHost.WaitForAsync(() => !view.IsAliasExpansionPending);
            Assert.Equal(before + " " + after, editor.Text);
            Assert.Equal(before.Length + 1, editor.CaretOffset);
        }

        var draft = SetDraft(shell, Alias, "x");
        draft.Select(Alias.Length, 1);
        shell.Window.KeyTextInput(" ");
        Assert.False(GetEditorView(shell).IsAliasExpansionPending);
        Assert.Equal(Alias + " ", draft.Text);

        draft = SetDraft(shell, Alias, "");
        shell.Window.KeyTextInput(";");
        Assert.Equal(Alias + ";", draft.Text);
        draft = SetDraft(shell, Alias, "");
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(Alias + Environment.NewLine, draft.Text);
        draft = SetDraft(shell, Alias, "");
        await shell.Window.Clipboard!.SetTextAsync(" ");
        await GetEditorView(shell).PasteAsync();
        Assert.Equal(Alias + " ", draft.Text);
        Assert.False(GetEditorView(shell).IsAliasExpansionPending);
        draft = SetDraft(shell, "", "");
        shell.Window.KeyTextInput(Alias + " ");
        Assert.Equal(Alias + " ", draft.Text);
        Assert.False(GetEditorView(shell).IsAliasExpansionPending);

        var runspace = shell.ViewModel.SelectedRunspace!;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        foreach (var stopped in new[] { false, true })
        {
            runspace.IsDebuggerStopped = stopped;
            Assert.True(command.Focus());
            command.Text = Alias;
            command.CaretIndex = Alias.Length;
            shell.Window.KeyTextInput(" ");
            Assert.Equal(Alias + " ", command.Text);
            Assert.False(GetEditorView(shell).IsAliasExpansionPending);
        }
    }

    [AvaloniaFact]
    public async Task ExplicitExpansionPreservesTheDraftAndIsOneUndoStep()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        const string prefix = "# Keep this\r\nWrite-Output 1; ";
        const string suffix = " -InputObject 'kept' # Keep this too\r\n";
        var document = shell.ViewModel.SelectedDocument!;
        var editor = SetDraft(shell, prefix + "psa-edi", suffix);

        shell.Window.KeyTextInput("t");
        shell.Window.KeyTextInput(" ");
        const string edited = prefix + "psa-edit " + suffix;
        // Let asynchronous editor work settle; typing does not rewrite the alias.
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal(edited, document.Text);
        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        editor.CaretOffset = prefix.Length + 3;

        ExpandWithKeyboard(shell);
        const string expanded = prefix + "Write-Output " + suffix;
        await UiTestHost.WaitForAsync(() => document.Text == expanded);
        Assert.Equal(prefix.Length + "Write-Output".Length, editor.CaretOffset);
        Assert.Equal(0, editor.SelectionLength);
        Assert.False(GetEditorView(shell).IsCompletionWindowOpen);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-alias-expansion.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
        Assert.Equal(edited, document.Text);
        shell.Window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.Y, null);
        Assert.Equal(expanded, document.Text);

        editor = SetDraft(shell, Alias, "");
        shell.Window.KeyTextInput(";");
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal(Alias + ";", document.Text);
        Assert.Equal(Alias.Length + 1, editor.CaretOffset);
    }

    [AvaloniaFact]
    public async Task MenuAndShortcutUseLiveAliasesFromOnlyTheSelectedRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = shell.ViewModel.SelectedDocument!;
        var first = shell.ViewModel.SelectedRunspace!;
        await RunSetupAsync(shell, "Set-Alias psa-edit Get-Item");
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = shell.ViewModel.SelectedRunspace!;
        Assert.NotSame(first, second);

        await AssertNotExpandedAsync(shell, Alias, "");
        await RunSetupAsync(shell, "Set-Alias psa-edit Get-Location");
        SetDraft(shell, "Write-Output 1 | " + Alias, " # end");
        var item = shell.Window.FindControl<MenuItem>("ExpandAliasMenuItem")!;
        var editMenu = Assert.IsType<MenuItem>(item.Parent);
        Click(editMenu);
        await UiTestHost.WaitForAsync(() => editMenu.IsSubMenuOpen && item.Bounds.Height > 0);
        Click(item);
        await UiTestHost.WaitForAsync(() => document.Text == "Write-Output 1 | Get-Location # end");

        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        SetDraft(shell, Alias, " 'argument'");
        ExpandWithKeyboard(shell);
        await UiTestHost.WaitForAsync(() => document.Text == "Write-Output 'argument'");

        shell.ViewModel.SelectedRunspace = first;
        SetDraft(shell, Alias, " 'argument'");
        ExpandWithKeyboard(shell);
        await UiTestHost.WaitForAsync(() => document.Text == "Get-Item 'argument'");
    }

    [AvaloniaFact]
    public async Task ShortcutLeavesArgumentsCommentsStringsPathsSelectionsAndCommandBarAlone()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await RunSetupAsync(shell, "Set-Alias psa-edit Write-Output");
        foreach (var (before, after) in new[]
        {
            ("Write-Output psa-edi", ""),
            ("Write-Output -InputObject psa-edi", " # suffix"),
            ("# psa-edi", "\nWrite-Output 1"),
            ("<#\npsa-edi", "\n#>"),
            ("'psa-edi", "'"),
            ("\"$(psa-edi", ")\""),
            ("@'\npsa-edi", "\n'@"),
            ("./psa-edi", ""),
            ("Directory\\psa-edi", ""),
            ("psa-edi", ".ps1"),
            ("& psa-edi", ""),
            ("function Test-PsaScope { psa-edi", " }")
        })
        {
            SetDraft(shell, before, after);
            shell.Window.KeyTextInput("t");
            await AssertNotExpandedAsync(shell, before + "t", after, resetDraft: false);
        }

        var editor = SetDraft(shell, Alias, "");
        editor.Select(0, Alias.Length);
        ExpandWithKeyboard(shell);
        Assert.Equal(Alias, editor.SelectedText);

        var commandBox = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!
            .FindControl<TextBox>("CommandBox")!;
        Assert.True(commandBox.Focus());
        commandBox.Text = "psa-edi";
        commandBox.CaretIndex = commandBox.Text.Length;
        shell.Window.KeyTextInput("t");
        shell.Window.KeyTextInput(";");
        ExpandWithKeyboard(shell);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal(Alias + ";", commandBox.Text);
        Assert.Equal(Alias, editor.Text);
    }

    [AvaloniaFact]
    public async Task DiscardsLateRepliesEvenWhenTheOriginalEditorStateIsRestored()
    {
        var session = new DelayedAliasSession();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(session));
        var vm = shell.ViewModel;
        var document = vm.SelectedDocument!;
        var runspace = vm.SelectedRunspace!;
        vm.NewDocumentCommand.Execute(null);
        var otherDocument = vm.SelectedDocument!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = vm.SelectedRunspace!;
        vm.SelectedDocument = document;
        vm.SelectedRunspace = runspace;
        var editor = SetDraft(shell, Alias, "");

        foreach (var invalidate in new Action[]
        {
            () => { vm.SelectedRunspace = otherRunspace; vm.SelectedRunspace = runspace; },
            () => { vm.SelectedDocument = otherDocument; vm.SelectedDocument = document; GetEditorView(shell).FocusEditor(); },
            () => { editor.CaretOffset--; editor.CaretOffset++; },
            () => { runspace.IsBusy = true; runspace.IsBusy = false; },
            () =>
            {
                shell.Window.KeyTextInput("x");
                shell.Window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            }
        })
        {
            editor = SetDraft(shell, Alias, "");
            ExpandWithKeyboard(shell);
            var pending = Assert.IsType<AliasRequest>(session.Pending);
            Assert.False(pending.CancellationToken.IsCancellationRequested);

            invalidate();
            Assert.True(pending.CancellationToken.IsCancellationRequested);
            pending.Reply.SetResult(new AliasExpansion(0, Alias.Length, "Write-Output"));
            session.Pending = null;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(Alias, document.Text);
        }

        SetDraft(shell, Alias, "");
        ExpandWithKeyboard(shell);
        Assert.IsType<AliasRequest>(session.Pending).Reply.SetResult(new AliasExpansion(0, Alias.Length, "Write-Output"));
        await UiTestHost.WaitForAsync(() => document.Text == "Write-Output");
    }

    [AvaloniaFact]
    public async Task AutoExpansionCannotRewriteAfterItsContextChangesAndReturns()
    {
        var session = new DelayedAliasSession();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(session));
        var owner = shell.ViewModel;
        owner.AutoExpandAliases = true;
        var document = owner.SelectedDocument!;
        var runspace = owner.SelectedRunspace!;
        owner.NewDocumentCommand.Execute(null);
        var otherDocument = owner.SelectedDocument!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = owner.SelectedRunspace!;
        owner.SelectedDocument = document;
        owner.SelectedRunspace = runspace;
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        var editor = SetDraft(shell, Alias, "");

        foreach (var invalidate in new Action[]
        {
            () => { editor.Document.Insert(0, "#"); editor.Document.Remove(0, 1); },
            () => { editor.CaretOffset--; editor.CaretOffset++; },
            () => { editor.Select(0, 1); editor.TextArea.ClearSelection(); },
            () => { Assert.True(commandBox.Focus()); Assert.True(GetEditorView(shell).FocusEditor()); },
            () => { owner.SelectedDocument = otherDocument; owner.SelectedDocument = document; },
            () => { owner.SelectedRunspace = otherRunspace; owner.SelectedRunspace = runspace; },
            () => { runspace.IsBusy = true; runspace.IsBusy = false; },
            () => { runspace.IsDebuggerStopped = true; runspace.IsDebuggerStopped = false; },
            () => { owner.AutoExpandAliases = false; owner.AutoExpandAliases = true; },
            () => shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null)
        })
        {
            editor = SetDraft(shell, Alias, "");
            var view = GetEditorView(shell);
            shell.Window.KeyTextInput(" ");
            var pending = Assert.IsType<AliasRequest>(session.Pending);
            Assert.Equal(Alias, pending.Text);
            Assert.Equal(Alias.Length, pending.Caret);
            Assert.False(pending.CancellationToken.IsCancellationRequested);
            Assert.Equal(Alias + " ", document.Text);

            invalidate();
            Assert.True(pending.CancellationToken.IsCancellationRequested);
            Assert.Equal(Alias + " ", document.Text);
            editor = SetDraft(shell, Alias + " ", "");
            pending.Reply.SetResult(new AliasExpansion(0, Alias.Length, "Write-Output"));
            session.Pending = null;
            await UiTestHost.WaitForAsync(() => !view.IsAliasExpansionPending);
            Assert.Equal(Alias + " ", editor.Text);
            Assert.Equal(Alias.Length + 1, editor.CaretOffset);
        }
    }

    [AvaloniaFact]
    public async Task ExplicitIntelliSenseWinsAndNormalSpaceCompletionUsesTheCurrentDraft()
    {
        var session = new DelayedAliasSession();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(session));
        shell.ViewModel.AutoExpandAliases = true;
        var view = GetEditorView(shell);
        foreach (var modifiers in new[] { RawInputModifiers.Control, RawInputModifiers.Control | RawInputModifiers.Shift })
        {
            var editor = SetDraft(shell, Alias, "");
            shell.Window.KeyTextInput(" ");
            var pending = Assert.IsType<AliasRequest>(session.Pending);
            shell.Window.KeyPress(Key.Space, modifiers, PhysicalKey.Space, null);
            var signature = modifiers.HasFlag(RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => signature ? FindSignature() is not null : view.IsCompletionWindowOpen);
            Assert.True(pending.CancellationToken.IsCancellationRequested);
            session.Pending = null;
            pending.Reply.SetResult(new AliasExpansion(0, Alias.Length, "Write-Output"));
            await UiTestHost.WaitForAsync(() => !view.IsAliasExpansionPending);
            Assert.Equal(Alias + " ", editor.Text);
            Assert.Equal(Alias.Length + 1, editor.CaretOffset);
            Assert.Equal(signature, FindSignature() is not null);
            Assert.Equal(!signature, view.IsCompletionWindowOpen);
            shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

            editor = SetDraft(shell, Alias, "");
            shell.Window.KeyPress(Key.Space, modifiers, PhysicalKey.Space, null);
            await UiTestHost.WaitForAsync(() => signature ? FindSignature() is not null : view.IsCompletionWindowOpen);
            shell.Window.KeyTextInput(" ");
            Assert.Null(session.Pending);
            Assert.Equal(Alias + " ", editor.Text);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && session.CompletionText == Alias + " ");
            shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }

        foreach (var expands in new[] { true, false })
        {
            session.CompletionText = null;
            var editor = SetDraft(shell, Alias[..^1], "");
            shell.Window.KeyTextInput(Alias[^1..]);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && session.CompletionText == Alias);
            shell.Window.KeyTextInput(" ");
            var pending = Assert.IsType<AliasRequest>(session.Pending);
            session.Pending = null;
            pending.Reply.SetResult(expands ? new AliasExpansion(0, Alias.Length, "Write-Output") : null);
            var expected = expands ? "Write-Output " : Alias + " ";
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && session.CompletionText == expected);
            Assert.Equal(expected, editor.Text);
            Assert.Equal(expected.Length, editor.CaretOffset);
            shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(view.IsCompletionWindowOpen);
        }

        CommandSignatureCard? FindSignature() => view.FindControl<Canvas>("SignatureHelpOverlay")!
            .Children.OfType<CommandSignatureCard>().SingleOrDefault();
    }

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var point = control.TranslatePoint(center, root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private static MenuItem GetAutoExpandToggle(UiShellHandle shell) =>
        shell.Window.FindControl<MenuItem>("AutoExpandAliasesMenuItem")!;

    private static async Task ClickAutoExpandToggleAsync(UiShellHandle shell)
    {
        var toggle = GetAutoExpandToggle(shell);
        var menu = Assert.IsType<MenuItem>(toggle.Parent);
        Click(menu);
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && toggle.Bounds.Height > 0);
        Click(toggle);
    }

    private static async Task CloseAsync(UiShellHandle shell)
    {
        shell.Window.Close();
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
    }

    private static DocumentEditorView GetEditorView(UiShellHandle shell) =>
        UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);

    private static TextEditor SetDraft(UiShellHandle shell, string before, string after)
    {
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = before + after;
        var editorView = GetEditorView(shell);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        Assert.True(editorView.FocusEditor());
        editor.CaretOffset = before.Length;
        editor.TextArea.ClearSelection();
        return editor;
    }

    private static void ExpandWithKeyboard(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.L, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.L, null);

    private static async Task AssertNotExpandedAsync(UiShellHandle shell, string before, string after, bool resetDraft = true)
    {
        if (resetDraft)
        {
            SetDraft(shell, before, after);
        }

        shell.ViewModel.StatusText = "Ready";
        ExpandWithKeyboard(shell);
        await UiTestHost.WaitForAsync(() => shell.ViewModel.StatusText == NotExpanded);
        Assert.Equal(before + after, shell.ViewModel.SelectedDocument!.Text);
        Assert.Equal(before.Length, shell.ViewModel.SelectedDocument.CaretOffset);
    }

    private static async Task RunSetupAsync(UiShellHandle shell, string script)
    {
        var runspace = shell.ViewModel.SelectedRunspace!;
        runspace.CommandText = script;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal("Completed with 0 outputs and 0 errors.", runspace.StatusText);
    }

    private sealed record AliasRequest(string Text, int Caret, CancellationToken CancellationToken)
    {
        // A deliberately noncooperative lookup: cancellation does not complete this task.
        public TaskCompletionSource<AliasExpansion?> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class GatedPreferenceStore : IEditorAliasPreferenceStore
    {
        private readonly JsonEditorAliasPreferenceStore _store = new();

        public TaskCompletionSource FirstWriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowFirstWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> LoadAsync(string profileRoot, CancellationToken cancellationToken)
        {
            Assert.False(Dispatcher.UIThread.CheckAccess());
            return _store.LoadAsync(profileRoot, cancellationToken);
        }

        public async Task SaveAsync(string profileRoot, bool autoExpandAliases, CancellationToken cancellationToken)
        {
            Assert.False(Dispatcher.UIThread.CheckAccess());
            if (FirstWriteStarted.TrySetResult())
            {
                await AllowFirstWrite.Task.WaitAsync(cancellationToken);
            }
            await _store.SaveAsync(profileRoot, autoExpandAliases, cancellationToken);
        }
    }

    private sealed class DelayedAliasSession : IPowerShellSession, IPowerShellSessionManager
    {
        public AliasRequest? Pending { get; set; }
        public string? CompletionText { get; set; }
        public string Name => "delayed-aliases";

        public Task<AliasExpansion?> GetAliasExpansionAsync(string scriptText, int caretOffset, CancellationToken cancellationToken) =>
            (Pending = new AliasRequest(scriptText, caretOffset, cancellationToken)).Reply.Task;

        public Task<CommandSignatureHelp?> GetCommandSignatureHelpAsync(
            string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            Task.FromResult<CommandSignatureHelp?>(new(Alias, "Write-Output", "Fixture",
                [new("Default", "Write-Output [-InputObject] <Object[]>", true, null, [])]));

        public Task<IReadOnlyList<CompletionItem>> CompleteEditorAsync(
            string scriptText, int cursorIndex, CancellationToken cancellationToken)
        {
            CompletionText = scriptText;
            return Task.FromResult<IReadOnlyList<CompletionItem>>([new("candidate", "candidate", "Fixture", cursorIndex, 0)]);
        }

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken) => Task.FromResult<IPowerShellSession>(this);
        public IReadOnlyList<BreakpointInfo> GetBreakpointSnapshot() => [];
        public Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]);
        public Task<IReadOnlyList<CompletionItem>> CompleteAsync(string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        public Task<string> GetPromptTextAsync(CancellationToken cancellationToken) => Task.FromResult("PS> ");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<ChannelReader<SessionEvent>> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompletionItem>> CompletePausedDebuggerAsync(DebugStopInfo stop, string scriptText, int cursorIndex, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<HelpContent> GetHelpAsync(string commandName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProviderEntry>> GetChildrenAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BreakpointInfo?> ToggleLineBreakpointAsync(string sourcePath, int line, int column, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BreakpointInfo> AddLineBreakpointAsync(string sourcePath, int line, CancellationToken cancellationToken,
            bool deferBinding) =>
            throw new NotSupportedException();
        public Task<bool> SetBreakpointEnabledAsync(int breakpointId, bool enabled, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> SetLineBreakpointConditionAsync(int breakpointId, string? condition, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RemoveBreakpointAsync(int breakpointId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ResumeDebuggerAsync(DebugResumeActionKind action, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteDebuggerCommandAsync(string commandText, int frameIndex, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<DebuggerWatchResult> EvaluatePausedWatchAsync(string expression, int frameIndex, DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteWatchExpressionAsync(string expression, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop, int debuggerFrame,
            CancellationToken cancellationToken, bool evaluateDeferred) => throw new NotSupportedException();
        public Task SetInspectablePropertyAsync(object target, string propertyName, object? value, CancellationToken cancellationToken,
            DebugStopInfo? debuggerStop, int debuggerFrame) => throw new NotSupportedException();
    }
}
