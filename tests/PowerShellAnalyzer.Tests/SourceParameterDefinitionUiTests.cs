using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceParameterDefinitionUiTests
{
    private const string ParameterBlock = "param([Alias('Delay')][int] $Timeout = 7, [string] $Station = 'East relay')";
    private const string Function = "function Get-RelayReport {\n    " + ParameterBlock + "\n    throw 'Must not execute'\n}\n";

    [AvaloniaTheory]
    [InlineData("buffer")]
    [InlineData("helper")]
    [InlineData("script")]
    [InlineData("module")]
    [InlineData("splat")]
    [InlineData("script-splat")]
    [InlineData("module-splat")]
    public async Task ShortcutTargetsTheExactParameterWithoutExecutingTheCommand(string route)
    {
        var token = TestContext.Current.CancellationToken;
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var owner = shell.ViewModel;
            var runspace = owner.SelectedRunspace!;
            var window = shell.Window;
            string? target = null;
            string declaration;
            string call;
            string anchor;
            if (route == "buffer")
            {
                declaration = Function;
                call = declaration + "\nGet-RelayReport -DELAY:12";
                anchor = "-DELAY";
            }
            else
            {
                var path = Path.Combine(root.FullName, "Call.ps1");
                target = Path.Combine(root.FullName, route.StartsWith("module", StringComparison.Ordinal) ? "Relay.psm1" : "Report.ps1");
                declaration = route switch
                {
                    "module" or "module-splat" => Function + "Export-ModuleMember -Function Get-RelayReport\n",
                    "script" or "script-splat" => "# Relay report settings\n" + ParameterBlock + "\nthrow 'Must not execute'\n",
                    _ => Function
                };
                call = route switch
                {
                    "module" => "Import-Module \"$PSScriptRoot/Relay.psm1\"\nRelay\\Get-RelayReport -Delay 12",
                    "module-splat" => "Import-Module \"$PSScriptRoot/Relay.psm1\"\n$options = @{ 'Delay' = 12 }\nRelay\\Get-RelayReport @options",
                    "script" => "& \"$PSScriptRoot/Report.ps1\" -Delay 12",
                    "script-splat" => "$options = @{ 'Delay' = 12 }\n& \"$PSScriptRoot/Report.ps1\" @options",
                    "splat" => ". \"$PSScriptRoot/Report.ps1\"\n$options = @{ 'Delay' = 12 }\nGet-RelayReport @options",
                    _ => ". \"$PSScriptRoot/Report.ps1\"\nGet-RelayReport -Delay 12"
                };
                anchor = route.Contains("splat", StringComparison.Ordinal) ? "'Delay'" : "-Delay";
                await File.WriteAllTextAsync(target, declaration, token);
                await File.WriteAllTextAsync(path, call, token);
                await owner.OpenFolderAsync(root.FullName, token);
                await owner.OpenDocumentFromPathAsync(path, token);
            }

            await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
            var caller = owner.SelectedDocument!;
            caller.Text = call;
            await UiTestHost.WaitForAsync(() => ActiveEditor().Text == call);
            var editor = ActiveEditor();
            Assert.True(editor.TextArea.Focus());
            var from = call.LastIndexOf(anchor, StringComparison.Ordinal) + 3;
            var use = await PowerShellScriptParseService.GetSourceParameterUseAsync(call, from, token);
            Assert.NotNull(use);
            if (route.StartsWith("script", StringComparison.Ordinal))
            {
                var request = new WorkspaceCompletionRequest(root.FullName, new(caller.SourcePath!, call, 0), use.CommandOffset, []);
                Assert.NotNull(await runspace.Session.GetWorkspaceScriptDefinitionAsync(request, token));
            }
            editor.CaretOffset = from;
            Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
            var destination = declaration.IndexOf("$Timeout", StringComparison.Ordinal);
            try
            {
                await UiTestHost.WaitForAsync(() => owner.SelectedDocument?.SourcePath == target &&
                    ActiveEditor().CaretOffset == destination && ActiveEditor().TextArea.IsFocused);
            }
            catch (TimeoutException error) { throw new InvalidOperationException(owner.StatusText, error); }
            Assert.Contains("parameter definition", owner.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("-Timeout", owner.StatusText, StringComparison.Ordinal);
            Assert.Equal(target is null ? call : declaration, ActiveEditor().Text);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);

            if (route == "splat")
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "parameter-definition-from-splat.png", shell.ContentRoot)));

            Press(window, Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, caller) && ActiveEditor().CaretOffset == from);

            TextEditor ActiveEditor() => UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ContextMenuShowsDefinitionForAParameterWithoutMovingTheInitialCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        const string source = Function + "\nGet-RelayReport -Delay 12";
        shell.ViewModel.SelectedDocument!.Text = source;
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = 0;
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        var caret = source.IndexOf("-Delay", StringComparison.Ordinal) + 3;
        var pos = view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(caret)), VisualYPosition.TextMiddle);
        Click(window, view.TranslatePoint(pos - view.ScrollOffset + new Vector(2, 0), window)!.Value, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Go to Definition") && item.Bounds.Width > 0));
        var command = view.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Go to Definition"));
        var popup = TopLevel.GetTopLevel(command)!;
        Click(popup, command.TranslatePoint(new Point(command.Bounds.Width / 2, command.Bounds.Height / 2), popup)!.Value, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == source.IndexOf("$Timeout", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task DeclarationContextMenuFindsCallSitesButTheRegularShortcutStillFindsLocalVariableUses()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        const string source = "function Get-RelayReport { param([Alias('Delay')][int] $Timeout); $Timeout }\nGet-RelayReport -Delay 12";
        shell.ViewModel.SelectedDocument!.Text = source;
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        var offset = source.IndexOf("$Timeout", StringComparison.Ordinal) + 2;
        editor.CaretOffset = offset;
        var pos = view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)), VisualYPosition.TextMiddle);
        Click(window, view.TranslatePoint(pos - view.ScrollOffset + new Vector(2, 0), window)!.Value, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Find Parameter Call Sites") && item.Bounds.Width > 0));
        var action = view.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Find Parameter Call Sites"));
        var popup = TopLevel.GetTopLevel(action)!;
        Click(popup, action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value, MouseButton.Left);
        WorkspaceReferencesWindow? references = null;
        await UiTestHost.WaitForAsync(() => (references = window.OwnedWindows.OfType<WorkspaceReferencesWindow>().SingleOrDefault()) is { IsVisible: true });
        var list = references!.FindControl<ListBox>("ReferenceList")!;
        await UiTestHost.WaitForAsync(() => list.ItemCount == 2);
        Assert.Equal("Argument", Assert.IsType<WorkspaceReference>(list.SelectedItem).Kind);
        references.Close();
        await UiTestHost.WaitForAsync(() => !references.IsVisible && editor.TextArea.IsFocused);
        Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => (references = window.OwnedWindows.OfType<WorkspaceReferencesWindow>().SingleOrDefault()) is { IsVisible: true } &&
            references.FindControl<TextBlock>("ReferenceHeading")!.Text?.Contains("2 local sites", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(references!.FindControl<ListBox>("ReferenceList")!.Items.OfType<WorkspaceReference>(), row => row.Kind == "Argument");
        references.Close();
    }

    private static void Click(TopLevel target, Point point, MouseButton button)
    {
        target.MouseMove(point);
        target.MouseDown(point, button);
        target.MouseUp(point, button);
    }

    private static void Press(TopLevel target, Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        target.KeyPress(key, modifiers, physical, null);
        target.KeyRelease(key, modifiers, physical, null);
    }
}
