using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class UserSnippetLibraryUiTests
{
    private const string Body = """
        function Get-StationValue {
            param([string]$SiteName)
            [pscustomobject]@{ Station = $SiteName; Signal = 39 }
        }
        Get-StationValue -SiteName 'North dock'
        """;

    [AvaloniaFact]
    public async Task SelectionBecomesAPersistentLinkedSnippetAndProducesTheEditedResult()
    {
        var profile = Directory.CreateTempSubdirectory("psa-user-snippet-ui-");
        try
        {
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName))
            {
                var window = shell.Window;
                var document = shell.ViewModel.SelectedDocument!;
                var runspace = shell.ViewModel.SelectedRunspace!;
                var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
                document.Text = "# library source\n" + Body;
                var original = document.Text;
                await UiTestHost.WaitForAsync(() => editor.Text == original);
                editor.Select(original.Length - Body.Length, Body.Length);
                var library = await OpenAsync(window, "SaveSelectionAsSnippetMenuItem");
                var model = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
                var localEditor = library.FindControl<TextEditor>("SnippetBody")!;
                await UiTestHost.WaitForAsync(() => model.IsEditing && model.CanType && localEditor.Text == Body);
                Assert.Equal(Body, model.Body);
                var name = library.FindControl<TextBox>("SnippetName")!;
                var fields = library.FindControl<TextBox>("SnippetFields")!;
                var save = library.FindControl<Button>("SaveSnippetButton")!;
                name.Text = "ReadingFunction";
                await UiTestHost.WaitForAsync(() => model.ValidationText.Contains("already used", StringComparison.Ordinal) && !save.IsEnabled);
                name.Text = "Station value";
                library.FindControl<TextBox>("SnippetDescription")!.Text = "Reusable signal check";
                fields.Text = "not in source";
                await UiTestHost.WaitForAsync(() => model.ValidationText.Contains("occur exactly", StringComparison.Ordinal) && !save.IsEnabled);
                fields.Text = "Get-StationValue\nSiteName\nNorth dock";
                await UiTestHost.WaitForAsync(() => save.IsEnabled);
                library.Width = library.MinWidth;
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(library, "snippet-library-create-selection.png", shell.ContentRoot)));
                await ClickAsync(library, "SaveSnippetButton");
                await UiTestHost.WaitForAsync(() => model.Selected is { Name: "Station value", PersonalId: not null } && !model.IsEditing);
                Assert.Equal(original, document.Text);
                Assert.Empty(runspace.ResultRows);
                Assert.Contains(window.FindControl<MenuItem>("InsertSnippetMenuItem")!.Items.OfType<MenuItem>(), item =>
                    item.Tag is SnippetDefinition { Name: "Station value" });
                library.Close();
            }

            await using var reopened = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            var target = reopened.ViewModel.SelectedDocument!;
            target.Text = "";
            var targetEditor = UiTestHost.FindRequiredDescendant<TextEditor>(reopened.Window, "Editor");
            await UiTestHost.WaitForAsync(() => targetEditor.Text.Length == 0);
            var browser = await OpenAsync(reopened.Window, "SnippetLibraryMenuItem");
            var view = Assert.IsType<SnippetLibraryViewModel>(browser.DataContext);
            await UiTestHost.WaitForAsync(() => view.CanBrowse && view.Rows.Any(row => row.PersonalId.HasValue));
            browser.FindControl<TextBox>("SnippetQuery")!.Text = "signal check";
            await UiTestHost.WaitForAsync(() => view.Selected?.Name == "Station value" && view.Rows.Count == 1);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(browser, "snippet-library-personal.png", reopened.ContentRoot)));
            await ClickAsync(browser, "InsertLibrarySnippetButton");
            await UiTestHost.WaitForAsync(() => targetEditor.TextArea.IsFocused && targetEditor.SelectedText == "Get-StationValue");
            reopened.Window.KeyTextInput("Get-HarborValue");
            Assert.Contains("Get-HarborValue -SiteName", target.Text, StringComparison.Ordinal);
            Tab(reopened.Window);
            Assert.Equal("SiteName", targetEditor.SelectedText);
            reopened.Window.KeyTextInput("Location");
            Assert.Contains("Station = $Location", target.Text, StringComparison.Ordinal);
            Tab(reopened.Window);
            reopened.Window.KeyTextInput("Harbor 22");
            Tab(reopened.Window);
            await reopened.ViewModel.RunDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => reopened.ViewModel.SelectedRunspace is { IsBusy: false } tab &&
                tab.ConsoleTranscript.Contains("Harbor 22", StringComparison.Ordinal));
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task BuiltInsStayReadOnlyAndPersonalCopiesCanBeRenamedAndDeleted()
    {
        var profile = Directory.CreateTempSubdirectory("psa-user-snippet-edits-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            var library = await OpenAsync(shell.Window, "SnippetLibraryMenuItem");
            var view = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
            await UiTestHost.WaitForAsync(() => view.CanCopy);
            Assert.Null(view.Selected!.PersonalId);
            Assert.False(library.FindControl<Button>("EditSnippetButton")!.IsEnabled);
            Assert.False(library.FindControl<Button>("DeleteSnippetButton")!.IsEnabled);
            await ClickAsync(library, "CopySnippetButton");
            library.FindControl<TextBox>("SnippetName")!.Text = "My copy";
            await ClickAsync(library, "SaveSnippetButton");
            await UiTestHost.WaitForAsync(() => view.CanEdit && view.Selected?.Name == "My copy");
            var id = view.Selected!.PersonalId;
            await ClickAsync(library, "EditSnippetButton");
            library.FindControl<TextBox>("SnippetName")!.Text = "My saved copy";
            var body = library.FindControl<TextEditor>("SnippetBody")!;
            library.FindControl<TextBox>("SnippetFields")!.Text = "";
            body.Text = "'edited without running'";
            await UiTestHost.WaitForAsync(() => view.Body == body.Text);
            await ClickAsync(library, "SaveSnippetButton");
            await UiTestHost.WaitForAsync(() => view.CanEdit && view.Selected?.Name == "My saved copy");
            Assert.Equal(id, view.Selected!.PersonalId);
            Assert.Null(view.Rows.FirstOrDefault(row => row.Name == "My copy"));
            await ClickAsync(library, "DeleteSnippetButton");
            Assert.True(view.IsConfirmingDelete);
            Assert.Contains(view.Rows, row => row.Name == "My saved copy");
            await ClickAsync(library, "ConfirmSnippetDeleteButton");
            await UiTestHost.WaitForAsync(() => !view.IsConfirmingDelete && view.Rows.All(row => row.PersonalId is null));
            Assert.Contains(shell.ViewModel.Snippets, snippet => snippet.Name == "ReadingFunction");
            Assert.DoesNotContain(shell.ViewModel.Snippets, snippet => snippet.Name == "My saved copy");
            library.Close();
        }
        finally { profile.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task AChangedEditorDoesNotReceiveAnInsertionFromTheOpenLibrary()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var model = shell.ViewModel;
        var original = model.SelectedDocument!;
        var library = await OpenAsync(shell.Window, "SnippetLibraryMenuItem");
        original.Text = "# changed while the picker was open";
        await ClickAsync(library, "InsertLibrarySnippetButton");
        await UiTestHost.WaitForAsync(() => !library.IsVisible && model.StatusText.Contains("not inserted", StringComparison.Ordinal));
        Assert.Equal("# changed while the picker was open", original.Text);
    }

    [AvaloniaFact]
    public async Task AnUnreadablePersonalCatalogDoesNotDisableTheBuiltInLibrary()
    {
        var profile = Directory.CreateTempSubdirectory("psa-user-snippet-corrupt-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(profile.FullName, "Editor"));
            var path = Path.Combine(directory.FullName, "user-snippets.json");
            await File.WriteAllTextAsync(path, "not json", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile.FullName);
            var library = await OpenAsync(shell.Window, "SnippetLibraryMenuItem");
            var view = Assert.IsType<SnippetLibraryViewModel>(library.DataContext);
            await UiTestHost.WaitForAsync(() => view.Status.Contains("not valid JSON", StringComparison.Ordinal));
            Assert.Contains(view.Rows, row => row is { Name: "ReadingFunction", PersonalId: null });
            Assert.False(view.CanNew);
            Assert.True(view.CanInsert);
            Assert.Equal("not json", await File.ReadAllTextAsync(path, token));
            library.Close();
        }
        finally { profile.Delete(recursive: true); }
    }

    private static async Task<SnippetLibraryWindow> OpenAsync(Window owner, string menu)
    {
        owner.FindControl<MenuItem>(menu)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<SnippetLibraryWindow>().Any());
        return Assert.Single(owner.OwnedWindows.OfType<SnippetLibraryWindow>());
    }

    private static async Task ClickAsync(Window window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var center = button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        if (window.IsVisible) window.MouseUp(center, MouseButton.Left);
    }

    private static void Tab(Window window) => window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
}
