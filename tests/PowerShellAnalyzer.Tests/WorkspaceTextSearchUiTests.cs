using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceTextSearchUiTests
{
    [AvaloniaFact]
    public async Task ShortcutFindsDraftsAndDiskAndOpensTheExactSelectedMatch()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-find-in-files-");
        try
        {
            var first = Path.Combine(folder.FullName, "01-Draft.ps1");
            var second = Path.Combine(folder.FullName, "02-Script.ps1");
            var clean = Path.Combine(folder.FullName, "03-Open-Tab.ps1");
            await File.WriteAllTextAsync(first, "# disk content", token);
            await File.WriteAllTextAsync(second, "# Config\r\n$node = 'North Beacon'\r\n", token);
            await File.WriteAllTextAsync(clean, "# Orchard", token);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "00-Notes.md"), "# Beacon", token);
            var archived = folder.CreateSubdirectory("archive");
            await File.WriteAllTextAsync(Path.Combine(archived.FullName, "Old.ps1"), "# Beacon", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await vm.OpenFolderAsync(folder.FullName, token);
            await vm.OpenDocumentFromPathAsync(first, token);
            var draft = vm.SelectedDocument!;
            draft.Text = "# Unsaved east beacon\n";
            await vm.OpenDocumentFromPathAsync(clean, token);
            var origin = vm.SelectedDocument!;
            Assert.False(origin.IsDirty);
            await File.WriteAllTextAsync(clean, "# external edit Beacon", token);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = 4;
            KeyInput(window, Key.F, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);

            Window? search = null;
            await UiTestHost.WaitForAsync(() => (search = window.OwnedWindows.SingleOrDefault(child => child.Title == "Find in Files"))?.IsVisible == true);
            Assert.NotNull(search);
            var query = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchQuery");
            var files = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchFiles");
            var results = UiTestHost.FindRequiredDescendant<ListBox>(search, "WorkspaceSearchResults");
            await UiTestHost.WaitForAsync(() => query.IsKeyboardFocusWithin);
            search.KeyTextInput("beacon");
            Assert.True(files.Focus());
            const string patterns = "*.ps1; !archive/**";
            search.KeyTextInput(patterns);
            KeyInput(search, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => results.ItemCount == 2 && results.SelectedIndex == 0);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(search, "workspace-find-in-files-path-filter.png", shell.ContentRoot)));

            var clear = UiTestHost.FindRequiredDescendant<Button>(search, "WorkspaceSearchClearFiles");
            Assert.True(clear.Focus());
            KeyInput(search, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => files.IsFocused && !clear.IsEffectivelyVisible && results.ItemCount == 0);
            KeyInput(search, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => results.ItemCount == 4);
            search.KeyTextInput(patterns);
            KeyInput(search, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => results.ItemCount == 2 && results.SelectedIndex == 0);

            Assert.True(query.Focus());
            KeyInput(search, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, results.SelectedIndex);
            search.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !search.IsVisible && vm.SelectedDocument?.SourcePath == second && vm.SelectedDocument.CaretLine == 2);
            TextEditor? active = null;
            await UiTestHost.WaitForAsync(() => (active = window.GetVisualDescendants().OfType<TextEditor>().SingleOrDefault(control =>
                control.IsEffectivelyVisible && control.TextArea.IsFocused && control.SelectedText == "Beacon")) is not null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(16, active!.Document.GetLocation(active.SelectionStart).Column);
            var targetCaret = active.CaretOffset;
            Assert.DoesNotContain("beacon", await File.ReadAllTextAsync(first, token), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("beacon", draft.Text, StringComparison.OrdinalIgnoreCase);
            KeyInput(window, Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, origin) &&
                window.GetVisualDescendants().OfType<TextEditor>().Any(control => control.TextArea.IsFocused && control.CaretOffset == 4));
            KeyInput(window, Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control | RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == second &&
                window.GetVisualDescendants().OfType<TextEditor>().Any(control =>
                    control.TextArea.IsFocused && control.CaretOffset == targetCaret && control.SelectionLength == 0));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task LateResultsCannotReplaceNewQueryOrReopenAnOldWorkspaceDialog()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-gated-find-in-files-");
        try
        {
            var current = folder.CreateSubdirectory("current");
            var replacement = folder.CreateSubdirectory("replacement");
            var delayed = new GatedTextSearch();
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IWorkspaceTextSearch>(delayed));
            var window = shell.Window;
            await shell.ViewModel.OpenFolderAsync(current.FullName, token);
            var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
            Assert.True(command.Focus());
            KeyInput(window, Key.F, PhysicalKey.F, RawInputModifiers.Meta | RawInputModifiers.Shift);
            Window? search = null;
            await UiTestHost.WaitForAsync(() => (search = window.OwnedWindows.SingleOrDefault(child => child.Title == "Find in Files"))?.IsVisible == true);
            Assert.NotNull(search);
            var query = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchQuery");
            var results = UiTestHost.FindRequiredDescendant<ListBox>(search, "WorkspaceSearchResults");
            await UiTestHost.WaitForAsync(() => query.IsKeyboardFocusWithin);

            Submit("older");
            var older = Assert.Single(delayed.Requests);
            var paths = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchFiles");
            paths.Text = "../outside/**";
            Assert.True(older.Token.IsCancellationRequested);
            Assert.False(UiTestHost.FindRequiredDescendant<Button>(search, "WorkspaceSearchButton").IsEnabled);
            paths.Text = "*.ps1; !archive/**";
            Submit("newer");
            var newer = delayed.Requests[1];
            Assert.True(newer.Files?.IncludesFile("Target.ps1"));
            Assert.False(newer.Files?.IncludesFile("archive/Target.ps1"));
            newer.Complete();
            await UiTestHost.WaitForAsync(() => results.Items.Cast<WorkspaceTextMatch>().SingleOrDefault()?.MatchedText == "newer");
            older.Complete();
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.Equal("newer", Assert.IsType<WorkspaceTextMatch>(results.SelectedItem).MatchedText);

            Submit("retired");
            var retired = delayed.Requests[2];
            Assert.Equal(current.FullName, retired.Root);
            await shell.ViewModel.OpenFolderAsync(replacement.FullName, token);
            await UiTestHost.WaitForAsync(() => !search.IsVisible && retired.Token.IsCancellationRequested);
            retired.Complete();
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.Equal(replacement.FullName, shell.ViewModel.WorkspaceFolderPath);
            Assert.DoesNotContain(window.OwnedWindows, child => child.IsVisible && child.Title == "Find in Files");

            void Submit(string input)
            {
                query.SelectAll();
                search.KeyTextInput(input);
                KeyInput(search, Key.Enter, PhysicalKey.Enter);
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ChangedLinesCannotStealSelectionAndEscapeRestoresCommandFocus()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-stale-find-in-files-");
        try
        {
            var first = Path.Combine(folder.FullName, "01-Draft.ps1");
            var second = Path.Combine(folder.FullName, "02-Script.ps1");
            await File.WriteAllTextAsync(first, "# disk content", token);
            await File.WriteAllTextAsync(second, "# Disk Beacon old", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            var main = vm.SelectedDocument;
            var menu = window.FindControl<MenuItem>("FindInFilesMenuItem")!;
            Assert.False(menu.IsEnabled);
            await vm.OpenFolderAsync(folder.FullName, token);
            await vm.OpenDocumentFromPathAsync(first, token);
            var draft = vm.SelectedDocument!;
            draft.Text = "# Draft Beacon old";
            vm.SelectedDocument = main;
            Assert.True(menu.IsEnabled);
            var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
            Assert.True(command.Focus());
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Window? search = null;
            await UiTestHost.WaitForAsync(() => (search = window.OwnedWindows.SingleOrDefault(child => child.Title == "Find in Files"))?.IsVisible == true);
            Assert.NotNull(search);
            var query = UiTestHost.FindRequiredDescendant<TextBox>(search, "WorkspaceSearchQuery");
            var results = UiTestHost.FindRequiredDescendant<ListBox>(search, "WorkspaceSearchResults");
            var status = UiTestHost.FindRequiredDescendant<TextBlock>(search, "WorkspaceSearchStatus");
            await UiTestHost.WaitForAsync(() => query.IsKeyboardFocusWithin);
            search.KeyTextInput("Beacon");
            KeyInput(search, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => results.ItemCount == 2 && results.SelectedIndex == 0);

            draft.Text = "# Draft Beacon revised";
            KeyInput(search, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => status.Text!.StartsWith("That line changed", StringComparison.Ordinal));
            Assert.Same(main, vm.SelectedDocument);
            Assert.True(search.IsVisible);

            await File.WriteAllTextAsync(second, "# Disk Beacon revised", token);
            KeyInput(search, Key.Down, PhysicalKey.ArrowDown);
            KeyInput(search, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => UiTestHost.FindRequiredDescendant<Button>(search, "WorkspaceSearchOpenButton").IsEnabled);
            Assert.Same(main, vm.SelectedDocument);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == second);
            search.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !search.IsVisible && command.IsFocused);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void KeyInput(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }

    private sealed class GatedTextSearch : IWorkspaceTextSearch
    {
        public List<Request> Requests { get; } = [];

        public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase, IReadOnlyList<WorkspaceTextBuffer> openBuffers,
            CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null)
        {
            var request = new Request(root, query, cancellationToken, files);
            Requests.Add(request);
            return request.Completion.Task;
        }

        public Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A canceled search must not open a result.");

        public sealed record Request(string Root, string Query, CancellationToken Token, WorkspaceSearchPathFilter? Files)
        {
            public TaskCompletionSource<WorkspaceTextSearchResults> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Complete() => Completion.SetResult(new(
                [new(Path.Combine(Root, "Target.ps1"), "Target.ps1", 1, 1, Query, "", Query, "", false)], false, false, 0));
        }
    }
}
