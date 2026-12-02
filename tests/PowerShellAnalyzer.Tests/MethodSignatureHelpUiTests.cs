using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class MethodSignatureHelpUiTests
{
    [AvaloniaTheory]
    [InlineData(700)]
    [InlineData(1060)]
    public async Task WorkspaceClassOpenerTracksArgumentsAndVerifiesTheModuleAgain(int width)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var marker = WorkspaceModuleMethodSignatureTests.WriteClass(files);
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        window.Width = width;
        window.Height = 700;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        const string head = WorkspaceModuleMethodSignatureTests.Preamble + """

            #region @1  Report a harbor reading
            $gauge = [PsaHarborGauge]::new('North Pier')
            $gauge.Describe
            """;
        const string tail = ") | Out-Null\n#endregion";
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        editor.Text = head + tail;
        editor.CaretOffset = head.Length;
        Assert.True(view.FocusEditor());
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => Model() is { IsRefreshing: false, ActiveParameter.Name: "count" });
        var card = Assert.IsType<CommandSignatureCard>(Card());
        Assert.Equal("PowerShell method | PsaHarborGauge | Module file: Route.psm1", Model()!.Origin);
        window.KeyTextInput("'North Pier'");
        await UiTestHost.WaitForAsync(() => Model() is { IsRefreshing: false, ActiveParameter.Name: "station" });
        window.KeyTextInput(",");
        window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => Model() is { IsRefreshing: false, ActiveParameter.Name: "limit" });
        Assert.Same(card, Card());
        const string arguments = "('North Pier', ";
        Assert.Equal((head + arguments + tail, head.Length + arguments.Length), (editor.Text, editor.CaretOffset));
        Assert.True(view.IsEditorFocused);
        var origin = card.TranslatePoint(default, view)!.Value;
        Assert.InRange(origin.X + card.Bounds.Width, 0, view.Bounds.Width + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"workspace-class-signature-{width}.png", shell.ContentRoot)));
        Assert.False(File.Exists(marker));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(Card());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => Model()?.ActiveParameter?.Name == "limit");

        var before = await File.ReadAllTextAsync(files.ModulePath, token);
        await File.WriteAllTextAsync(files.ModulePath, before.Replace("$limit", "$ceiling", StringComparison.Ordinal), token);
        editor.CaretOffset--;
        // A refresh uses the new declaration, or the workspace watcher invalidates the existing card.
        await UiTestHost.WaitForAsync(() => Model() is null or { IsRefreshing: false, ActiveParameter.Name: "ceiling" });
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => Model()?.ActiveParameter?.Name == "ceiling");

        CommandSignatureCard? Card() => view.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault();
        CommandSignatureViewModel? Model() => Card()?.DataContext as CommandSignatureViewModel;
    }

    [AvaloniaTheory]
    [InlineData(700)]
    [InlineData(960)]
    public async Task EditorMethodOpeningAndRefreshUseTheUnexecutedDraftDeclaration(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = width;
        window.Height = 680;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string head = """
            #region @1  Build a station label
            $psaDraftBuilder = [System.Text.StringBuilder]::new('Relay')
            $psaDraftBuilder.Append
            """;
        const string suffix = ") | Out-Null # keep\n#endregion";
        editor.Text = head + suffix;
        editor.CaretOffset = head.Length;
        Assert.True(view.FocusEditor());
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => Model() is { CommandName: "Append", IsRefreshing: false } signature &&
            signature.Origin == "Editor draft | .NET method | System.Text.StringBuilder");
        var card = Assert.IsType<CommandSignatureCard>(Card());
        window.KeyTextInput("' North'");
        await UiTestHost.WaitForAsync(() => Model() is { IsRefreshing: false, ActiveParameter.TypeName: "string" });
        Assert.Same(card, Card());
        Assert.Equal((head + "(' North'" + suffix, head.Length + "(' North'".Length), (editor.Text, editor.CaretOffset));
        Assert.True(view.IsEditorFocused);
        var origin = card.TranslatePoint(default, view)!.Value;
        Assert.InRange(origin.X + card.Bounds.Width, 0, view.Bounds.Width + 1);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"editor-draft-method-help-{width}.png", shell.ContentRoot)));
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(Card());

        CommandSignatureCard? Card() => view.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault();
        CommandSignatureViewModel? Model() => Card()?.DataContext as CommandSignatureViewModel;
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task TypedLiteralsRefreshTheOverloadInPlaceWithoutSubmitting(bool editorSurface, bool interpolated)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 960;
        window.Height = 640;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        var method = interpolated ? "\"Peak reading: $([Math]::Max" : "[Math]::Max";
        var head = editorSurface ? "#region @1  Clamp the reported reading\n" + method : method;
        var tail = (interpolated ? "))\"" : ")") + (editorSurface ? "\n#endregion" : " | Out-String # keep");
        if (editorSurface)
        {
            editor.Text = head + tail;
            editor.CaretOffset = head.Length;
            Assert.True(view.FocusEditor());
        }
        else
        {
            Assert.True(command.Focus());
            command.Text = head + tail;
            command.CaretIndex = head.Length;
        }

        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => Signature() is { CommandName: "Max", IsRefreshing: false });
        var card = Card();
        window.KeyTextInput("17");
        await UiTestHost.WaitForAsync(() => IsActive("int", "val1"));
        window.KeyTextInput(".");
        window.KeyTextInput("5");
        await UiTestHost.WaitForAsync(() => IsActive("double", "val1"));
        window.KeyTextInput(",");
        window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => IsActive("double", "val2"));
        Assert.Same(card, Card());
        const string edited = "(17.5, ";
        Assert.Equal((head + edited + tail, head.Length + edited.Length), editorSurface
            ? (editor.Text, editor.CaretOffset) : (command.Text, command.CaretIndex));
        Assert.True(editorSurface ? view.IsEditorFocused : command.IsFocused);
        var surface = editorSurface ? "editor" : "command";
        var context = interpolated ? "interpolated" : "literal";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"{surface}-{context}-overload-signature.png", shell.ContentRoot)));

        var automatic = Signature()!.Syntax;
        Press(window, Key.PageDown, PhysicalKey.PageDown);
        Assert.NotEqual(automatic, Signature()!.Syntax);
        var manual = Signature()!.Syntax;
        window.KeyTextInput("18.25");
        await UiTestHost.WaitForAsync(() => Signature() is { IsRefreshing: false } model && model.Syntax == manual);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(Card());
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        CommandSignatureCard? Card() => editorSurface ? view.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault() :
            popup.IsOpen ? workspace.FindControl<CommandSignatureCard>("ReplSignatureCard") : null;

        CommandSignatureViewModel? Signature() => Card()?.DataContext as CommandSignatureViewModel;

        bool IsActive(string type, string name) => Signature() is { IsRefreshing: false, ActiveParameter: { } active } &&
            active.TypeName == type && active.Name == name;
    }

    [AvaloniaTheory]
    [InlineData(true, "([System.Text.StringBuilder]::new()).Append", "Append", "System.Text.StringBuilder")]
    [InlineData(false, "$station.Metadata['Names'][0].Substring", "Substring", "string")]
    public async Task TypedParenShowsSignatureForAProvenConstructorOrStoredPath(bool editorSurface, string receiver, string name, string type)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 960;
        window.Height = 640;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        if (!editorSurface)
        {
            var token = TestContext.Current.CancellationToken;
            var events = await runspace.Session.ExecuteAsync(new ExecutionRequest(
                "$global:station = [pscustomobject]@{ Metadata = @{ Names = @('Harbor station') } }"), token);
            await foreach (var item in events.ReadAllAsync(token))
            {
                Assert.IsNotType<ErrorReceivedEvent>(item);
            }
        }

        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        const string tail = ") | Out-String # keep";
        if (editorSurface)
        {
            editor.Text = receiver + tail;
            editor.CaretOffset = receiver.Length;
            Assert.True(editorView.FocusEditor());
        }
        else
        {
            Assert.True(command.Focus());
            command.Text = receiver + tail;
            command.CaretIndex = receiver.Length;
        }
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => Card()?.DataContext is CommandSignatureViewModel { IsRefreshing: false } model &&
            model.CommandName == name && model.Origin == ".NET method | " + type);
        Assert.Equal((receiver + "(" + tail, receiver.Length + 1),
            editorSurface ? (editor.Text, editor.CaretOffset) : (command.Text, command.CaretIndex));
        Assert.True(editorSurface ? editorView.IsEditorFocused : command.IsFocused);
        if (!editorSurface)
        {
            await UiTestHost.WaitForAsync(CardFitsWorkspace);
            var originalWidth = workspace.Bounds.Width;
            window.SetInspectorPaneWidth(300);
            await UiTestHost.WaitForAsync(() => workspace.Bounds.Width < originalWidth && CardFitsWorkspace());
            Assert.True(command.IsFocused);
            Assert.Equal(receiver.Length + 1, command.CaretIndex);
        }
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            editorSurface ? "editor-constructor-chain-signature.png" : "command-stored-receiver-signature.png", shell.ContentRoot)));
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(Card());
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        CommandSignatureCard? Card() => editorSurface ? editorView.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault()
            : popup.IsOpen ? workspace.FindControl<CommandSignatureCard>("ReplSignatureCard") : null;

        bool CardFitsWorkspace() => Card() is { Bounds.Width: >= 180 } card &&
            card.TranslatePoint(default, workspace) is { X: >= 0 } point && point.X + card.Bounds.Width <= workspace.Bounds.Width + 1;
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CollectionSignaturesOpenFromTypingAndNativeTabAcceptance(bool editorSurface)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var signaturePopup = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        var completionPopup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;

        const string head = "(1..6).PSWhere";
        const string suffix = ") | Out-String # keep";
        SetDraft(head + suffix, head.Length);
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => Active(Card()) == "expression");
        Assert.Equal("PowerShell method | object[]", Model().Origin);
        const string args = "{ $_ -gt 2 }, 'First', ";
        window.KeyTextInput(args);
        await UiTestHost.WaitForAsync(() => Active(Card()) == "numberToReturn");
        Assert.Contains("Argument 3", Model().ActiveParameterDetails);
        Assert.True(Model().IsMethodSignature);
        Assert.False(Model().IsDotNetMethod);
        AssertDraft(head + "(" + args + suffix, head.Length + 1 + args.Length);
        Assert.False(editorSurface ? view.IsCompletionWindowOpen : completionPopup.IsOpen);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            editorSurface ? "editor-powershell-where-signature.png" : "repl-powershell-where-signature.png", shell.ContentRoot)));
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => Card() is null);

        const string member = "@(1, 2).PSForE";
        const string accepted = "@(1, 2).PSForEach(";
        SetDraft(member, member.Length);
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editorSurface ? view.IsCompletionWindowOpen : completionPopup.IsOpen);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => Active(Card()) == "expression");
        AssertDraft(accepted, accepted.Length);
        Assert.Equal("1/7", Model().SetCounter);
        window.KeyTextInput("{ param($offset) $_ + $offset }, ");
        await UiTestHost.WaitForAsync(() => Active(Card()) == "arguments");
        Assert.Equal("2/2", Model().SetCounter);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        CommandSignatureCard? Card() => editorSurface ? view.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault() :
            signaturePopup.IsOpen ? workspace.FindControl<CommandSignatureCard>("ReplSignatureCard") : null;

        CommandSignatureViewModel Model() => Assert.IsType<CommandSignatureViewModel>(Card()!.DataContext);

        void SetDraft(string text, int caret)
        {
            if (editorSurface)
            {
                editor.Text = text;
                editor.CaretOffset = caret;
                Assert.True(view.FocusEditor());
            }
            else
            {
                Assert.True(command.Focus());
                command.Text = text;
                command.CaretIndex = caret;
            }
        }

        void AssertDraft(string text, int caret)
        {
            if (editorSurface)
            {
                Assert.True(view.IsEditorFocused);
                Assert.Equal((text, caret), (editor.Text, editor.CaretOffset));
            }
            else
            {
                Assert.True(command.IsFocused);
                Assert.Equal((text, caret), (runspace.CommandText, runspace.CommandCaretIndex));
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TypingOnlyTheOpeningParenthesisShowsMethodHelp(bool editorSurface)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        CommandSignatureCard? Card() => editorSurface ? view.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault()
            : popup.IsOpen ? workspace.FindControl<CommandSignatureCard>("ReplSignatureCard") : null;

        const string head = "('North relay').Substring";
        const string tail = ") | Out-String # keep";
        SetDraft(head + tail, head.Length);
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => Active(Card()) == "startIndex");
        Assert.Equal(".NET method | string", Assert.IsType<CommandSignatureViewModel>(Card()!.DataContext).Origin);
        AssertDraft(head + "(" + tail, head.Length + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            editorSurface ? "editor-method-opener-automatic.png" : "command-method-opener-automatic.png", shell.ContentRoot)));

        var existing = Card();
        window.KeyTextInput("'preview.Method'");
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => Active(Card()) == "startIndex");
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => Active(Card()) == "startIndex" &&
            !(editorSurface ? view.IsMethodOpeningSignaturePending : workspace.IsMethodOpeningSignaturePending));
        Assert.Same(existing, Card());
        const string quoted = "('preview.Method(";
        AssertDraft(head + quoted + "'" + tail, head.Length + quoted.Length);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.Null(Card());

        SetDraft("Write-Output ", "Write-Output ".Length);
        window.KeyTextInput("(");
        Assert.False(editorSurface ? view.IsMethodOpeningSignaturePending : workspace.IsMethodOpeningSignaturePending);
        Assert.Null(Card());
        AssertDraft("Write-Output (", "Write-Output (".Length);

        const string comment = "# [string]::Join";
        SetDraft(comment, comment.Length);
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => !(editorSurface ? view.IsMethodOpeningSignaturePending : workspace.IsMethodOpeningSignaturePending));
        Assert.Null(Card());
        AssertDraft(comment + "(", comment.Length + 1);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        void SetDraft(string text, int caret)
        {
            if (editorSurface)
            {
                editor.Text = text;
                editor.CaretOffset = caret;
                Assert.True(view.FocusEditor());
            }
            else
            {
                Assert.True(command.Focus());
                command.Text = text;
                command.CaretIndex = caret;
            }
            Assert.Null(Card());
        }

        void AssertDraft(string text, int caret)
        {
            if (editorSurface)
            {
                Assert.True(view.IsEditorFocused);
                Assert.Equal((text, caret), (editor.Text, editor.CaretOffset));
            }
            else
            {
                Assert.True(command.IsFocused);
                Assert.Equal((text, caret), (command.Text, command.CaretIndex));
                Assert.Equal((text, caret), (runspace.CommandText, runspace.CommandCaretIndex));
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DebugConsoleAutomaticallyShowsMethodHelpWithoutAdvancingTheStop(bool collection)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var path = PausedSignatureHelpIntegrationTests.ScriptPath;
        await vm.OpenDocumentFromPathAsync(path, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, PausedSignatureHelpIntegrationTests.StopLine,
            cancellationToken: token));
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame?.Index == 0);
        var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
        var transcriptCount = runspace.TranscriptBlocks.Count;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        var card = workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!;
        Assert.True(command.Focus());
        var head = collection ? "@(1, 2).PSWhere" : "[string]::Join";
        command.Text = head;
        command.CaretIndex = command.Text.Length;
        window.KeyTextInput("(");
        await UiTestHost.WaitForAsync(() => popup.IsOpen && Active(card) == (collection ? "expression" : "separator"));
        Assert.Contains("Stopped frame", Assert.IsType<CommandSignatureViewModel>(card.DataContext).Origin);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
        Assert.Equal(head + "(", runspace.CommandText);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(popup.IsOpen);
        Assert.True(await runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId, token));
        await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped);
    }

    [AvaloniaFact]
    public async Task EditorOverloadsFollowARealCommaEditAndDoNotEditTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string head = "# Browse overloads without executing the script\n('North relay').Substring(2";
        const string tail = ") | Out-String";
        editor.Text = head + tail;
        editor.CaretOffset = head.Length;
        Assert.True(view.FocusEditor());
        Request(window);

        CommandSignatureCard? Current() => view.GetVisualDescendants().OfType<CommandSignatureCard>().FirstOrDefault();
        await UiTestHost.WaitForAsync(() => Active(Current()) == "startIndex");
        var card = Assert.IsType<CommandSignatureCard>(Current());
        var signature = Assert.IsType<CommandSignatureViewModel>(card.DataContext);
        Assert.True(signature.IsDotNetMethod);
        Assert.Equal(".NET method | string", signature.Origin);
        Assert.Equal("1/2", signature.SetCounter);
        Press(window, Key.PageDown, PhysicalKey.PageDown);
        Assert.Equal("2/2", signature.SetCounter);
        Assert.Equal(head.Length, editor.CaretOffset);
        window.KeyTextInput(", ");
        await UiTestHost.WaitForAsync(() => Active(card) == "length");
        Assert.Same(card, Current());
        Assert.Equal(head + ", " + tail, editor.Text);
        Assert.Equal(head.Length + 2, editor.CaretOffset);
        Assert.True(view.IsEditorFocused);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Contains("Argument 2", Assert.IsType<CommandSignatureViewModel>(card.DataContext).ActiveParameterDetails);
        var topLeft = card.TranslatePoint(default, window)!.Value;
        Assert.True(new Rect(window.ClientSize).Contains(new Rect(topLeft, card.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-method-signature-overload-700.png", shell.ContentRoot)));
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => Current() is null);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task CommandBarShowsTheVerifiedMethodAndDismissesItWithoutSubmitting()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        var card = workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!;
        const string first = "[Math]::Max([Math]::Min(1, 2)";
        const string tail = ") | Out-String";
        Assert.True(command.Focus());
        window.KeyTextInput(first + tail);
        command.CaretIndex = first.Length;
        Request(window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && Active(card) == "val1");
        window.KeyTextInput(", ");
        await UiTestHost.WaitForAsync(() => popup.IsOpen && Active(card) == "val2");
        Assert.True(command.IsFocused);
        Assert.Equal(first + ", " + tail, command.Text);
        Assert.Equal(first.Length + 2, command.CaretIndex);
        Assert.False(workspace.FindControl<Popup>("CommandSuggestionPopup")!.IsOpen);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "command-method-signature-overload.png", shell.ContentRoot)));
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(popup.IsOpen);
        Assert.Equal(first + ", " + tail, runspace.CommandText);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static string? Active(CommandSignatureCard? card) =>
        card?.DataContext is CommandSignatureViewModel { IsRefreshing: false } model ? model.ActiveParameterLabel : null;

    private static void Request(Window window) => Press(window, Key.Space, PhysicalKey.Space,
        RawInputModifiers.Control | RawInputModifiers.Shift);

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
