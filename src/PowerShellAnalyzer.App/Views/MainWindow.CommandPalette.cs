using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    public static KeyGesture CommandPaletteGesture { get; } = new(Key.P, KeyModifiers.Shift |
        (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));

    private readonly Dictionary<string, long> _paletteRecent = new(StringComparer.Ordinal);
    private CommandPaletteWindow? _commandPaletteWindow;
    private long _paletteUse;

    private async void OnCommandPaletteClick(object? sender, RoutedEventArgs e) => await ShowCommandPaletteAsync();

    private async Task ShowCommandPaletteAsync()
    {
        if (DataContext is not MainWindowViewModel owner || !IsVisible || _isWorkspacePickerOpen) return;
        if (_commandPaletteWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var focus = FocusManager?.GetFocusedElement();
        var editor = DocumentArea.GetActiveEditorView();
        var document = owner.SelectedDocument;
        var revision = document?.TextRevision;
        var runspace = owner.SelectedRunspace;
        var draft = runspace?.CommandText;
        var folder = owner.WorkspaceFolderPath;
        var window = new CommandPaletteWindow
        {
            DataContext = new CommandPaletteViewModel(BuildPaletteActions(owner), _paletteRecent),
            Width = Math.Min(566, Math.Max(380, ClientSize.Width - 24)),
            Height = Math.Min(392, Math.Max(290, ClientSize.Height - 40))
        };
        _commandPaletteWindow = window;
        var chosen = await ShowKeyboardDialogAsync<PaletteAction?>(window);
        if (!ReferenceEquals(_commandPaletteWindow, window)) return;

        _commandPaletteWindow = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (!HasOwner()) return;
            if (focus is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control && GetTopLevel(control) == this)
                control.Focus();
            if (chosen is null || !HasOwner()) return;
            if (!ReferenceEquals(owner.SelectedDocument, document) || !ReferenceEquals(owner.SelectedRunspace, runspace) ||
                owner.WorkspaceFolderPath != folder || editor is not null && !ReferenceEquals(DocumentArea.GetActiveEditorView(), editor) ||
                chosen.RequiresUnchangedDraft && (document?.TextRevision != revision || runspace?.CommandText != draft) || !chosen.CanInvoke())
            {
                owner.StatusText = "The command context changed. Open the Command Palette and try again.";
                return;
            }

            // Use the actual menu action, including its parameters, confirmation and picker behavior.
            _paletteRecent[chosen.Id] = ++_paletteUse;
            chosen.Invoke();
        }, DispatcherPriority.Loaded);

        bool HasOwner() => IsVisible && ReferenceEquals(DataContext, owner) && _commandPaletteWindow is null;
    }

    private void CloseCommandPalette()
    {
        var window = _commandPaletteWindow;
        _commandPaletteWindow = null;
        window?.Close();
    }

    private IReadOnlyList<PaletteAction> BuildPaletteActions(MainWindowViewModel owner)
    {
        var actions = new List<PaletteAction>();
        var lineEditor = DocumentArea.GetActiveEditorView();
        var lineSelection = lineEditor?.LineSelection;
        var renameCaret = DocumentArea.GetActiveEditorHelpSource()?.CaretOffset;
        Add(NewFileMenuItem, "File", "untitled script");
        Add(OpenFileMenuItem, "File", "pick script browse");
        Add(OpenFolderMenuItem, "Workspace", "open project directory");
        Add(RecentWorkspaceMenuItem, "Workspace", "recent project files");
        Add(WorkspaceQuickOpenMenuItem, "Workspace", "go to file goto");
        Add(OpenDocumentsMenuItem, "File", "open editor tabs switch recent buffers");
        Add(RevealActiveFileMenuItem, "Workspace", "locate script sidebar");
        Add(FocusExplorerMenuItem, "Workspace", "tree sidebar");
        Add(ExplorerViewOptionsMenuItem, "Workspace", "filter hidden dotfiles bin obj build");
        Add(RefreshExplorerMenuItem, "Workspace", "reload files tree");
        Add(ExplorerGitChangesMenuItem, "Workspace", "source control review staged working tree changes");
        Add(CloseFileMenuItem, "File", "close tab");
        Add(ReopenClosedEditorMenuItem, "File", "undo close tab");
        Add(SaveFileMenuItem, "File", "write script");
        Add(SaveAsFileMenuItem, "File", "copy write script");
        Add(SaveAllMenuItem, "File", "write modified documents");
        Add(CompareWithDiskMenuItem, "File", "diff external changes");
        Add(MergeDiskChangesMenuItem, "File", "resolve external conflict");
        Add(PublishSourceMenuItem, "File", "print export rich syntax");
        Add(FindInFilesMenuItem, "Search", "workspace grep");
        Add(ReplaceInFilesMenuItem, "Search", "workspace edit multiple files");
        Add(WorkspaceSymbolsMenuItem, "Search", "function class enum definition");
        Add(DocumentMapMenuItem, "Search", "symbols map code navigation");
        Add(FocusScopeTrailMenuItem, "Search", "sticky scroll breadcrumb enclosing declaration");
        Add(NavigateLastEditMenuItem, "Search", "return recently edited changed line caret");
        Add(BookmarksMenuItem, "Search", "marked lines go to source");
        Add(WorkspaceProblemsMenuItem, "Search", "diagnostics lint analyzer");
        Add(FindReferencesMenuItem, "Search", "usages callers");
        Add(RenameWorkspaceSymbolMenuItem, "Search", "refactor function module export", () =>
            renameCaret.HasValue && DocumentArea.GetActiveEditorHelpSource()?.CaretOffset == renameCaret &&
            owner.SelectedDocument?.IsPowerShellScript == true && owner.CanOpenWorkspaceQuickOpen &&
            owner.SelectedRunspace is { IsBusy: false, IsDebuggerStopped: false }, requiresUnchangedDraft: true);
        Add(UndoWorkspaceReplaceMenuItem, "Search", "undo rename refactor replace workspace",
            () => owner.HasWorkspaceReplacementUndo, requiresUnchangedDraft: true);
        Add(FindConsoleOutputMenuItem, "Search", "console transcript output");
        Add(FormatDocumentMenuItem, "Edit", "beautify indent");
        Add(SnippetLibraryMenuItem, "Edit", "templates import snippets");
        Add(ExpandAliasMenuItem, "Edit", "expand command alias");
        Add(InsertFunctionHelpMenuItem, "Edit", "document function synopsis parameter", requiresUnchangedDraft: true);
        Add(InsertScriptHelpMenuItem, "Edit", "document script synopsis parameter",
            () => owner.SelectedDocument?.IsPowerShellScript == true, requiresUnchangedDraft: true);
        Add(NewRunspaceMenuItem, "Run", "new session tab");
        Add(UseWorkspaceFolderMenuItem, "Run", "cd pwd set location working directory workspace", () => owner.CanUseWorkspaceRunspaceLocation);
        Add(RevealRunspaceLocationMenuItem, "Workspace", "locate cwd pwd current directory", () => owner.CanUseWorkspaceRunspaceLocation);
        Add(CommandBuilderMenuItem, "Run", "compose parameters signature", () => CanBuildCommand(owner.SelectedRunspace));
        Add(CommandHistoryMenuItem, "Run", "previous command repl");
        Add(OutputHistoryMenuItem, "Run", "previous pipeline results compare");
        Add(SaveConsoleTranscriptMenuItem, "Run", "export console text log");
        Add(RunDocumentMenuItem, "Run", "execute script editor", requiresUnchangedDraft: true);
        Add(RunCommandMenuItem, "Run", "execute repl console", requiresUnchangedDraft: true);
        Add(StopAllRunspacesMenuItem, "Run", "cancel interrupt running commands pipelines runspaces");
        Add(ParseNowMenuItem, "Run", "parse script syntax");
        Add(CreateRunnableRegionMenuItem, "Regions", "assign hotkey shortcut wrap script block selection",
            () => lineEditor?.CanCreateRunnableRegion == true && lineSelection == lineEditor.LineSelection,
            requiresUnchangedDraft: true);
        Add(MoveEditorLinesUpMenuItem, "Edit", "reorder source block", CanEditLines, requiresUnchangedDraft: true);
        Add(MoveEditorLinesDownMenuItem, "Edit", "reorder source block", CanEditLines, requiresUnchangedDraft: true);
        Add(DuplicateEditorLinesAboveMenuItem, "Edit", "copy source block", CanEditLines, requiresUnchangedDraft: true);
        Add(DuplicateEditorLinesBelowMenuItem, "Edit", "copy source block", CanEditLines, requiresUnchangedDraft: true);
        Add(DeleteEditorLinesMenuItem, "Edit", "remove source block", CanEditLines, requiresUnchangedDraft: true);
        Add(ExportGroupedResultsMenuItem, "Results", "download table export csv");
        Add(PreviewResultsHtmlMenuItem, "Results", "report browser table");
        Add(ChartGroupedResultsMenuItem, "Results", "plot bubble graph heat map");
        Add(SummarizeGroupedResultsMenuItem, "Results", "summary count statistics");
        Add(SaveResultsSnapshotMenuItem, "Results", "export captured objects json");
        Add(SaveResultsLayoutWithFilterMenuItem, "Results", "save reusable criteria and report layout");
        Add(OpenResultsSnapshotMenuItem, "Results", "import captured objects json");
        Add(CompareSavedBaselineMenuItem, "Results", "diff current live results snapshot");
        Add(ToggleSidebarMenuItem, "View", "show hide file explorer");
        Add(ToggleInspectorMenuItem, "View", "show hide properties grid");
        Add(EditorAppearanceMenuItem, "View", "editor settings font size syntax highlighting colors word wrap line numbers");
        Add(ConsoleDisplayMenuItem, "View", "console repl transcript output width fit pane columns font size");
        Add(CenterShowBothMenuItem, "View", "restore split layout");
        Add(CenterMaximizeRunspaceMenuItem, "View", "focus output console");
        Add(CenterMaximizeEditorMenuItem, "View", "focus source script");
        Add(BrowsePowerShellHelpMenuItem, "Help", "cmdlet reference topics documentation");
        Add(AppHelpMenuItem, "Help", "workbench keyboard shortcuts guide");
        return actions;

        bool CanEditLines() => lineEditor?.CanEditLines == true && ReferenceEquals(DocumentArea.GetActiveEditorView(), lineEditor) &&
            lineEditor.LineSelection == lineSelection;

        void Add(MenuItem? menu, string group, string keywords, Func<bool>? availability = null, bool requiresUnchangedDraft = false)
        {
            if (menu is not { Name: { } id, Header: string title }) return;
            actions.Add(new(id, group, title, menu.InputGesture?.ToString() ?? string.Empty, keywords,
                () => (availability?.Invoke() ?? menu.IsEnabled) && IsMenuEnabled(menu),
                () => menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), requiresUnchangedDraft));
        }
    }

    private static bool IsMenuEnabled(MenuItem menu)
    {
        // A closed popup's visual items may not have refreshed their cached Command state.
        for (MenuItem? part = menu; part is not null; part = part.Parent as MenuItem)
        {
            if ((!ReferenceEquals(part, menu) && !part.IsEnabled) || !part.IsVisible || part.Command?.CanExecute(part.CommandParameter) is false)
                return false;
        }
        return true;
    }
}
