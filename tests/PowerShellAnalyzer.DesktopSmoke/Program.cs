using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;
using WorkbenchApp = PowerShellAnalyzer.App.App;

namespace PowerShellAnalyzer.DesktopSmoke;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not [_] and not [_, "--native-workspace-navigation"] and not [_, "--native-workspace-restart"] and
            not [_, "--workbench-parity"] and not [_, "--file-clipboard"] and not [_, "--workspace-files"] and
            not [_, "--runspace-tools"] and not [_, "--compact-workbench"] and not [_, "--html-native"] and not [_, "--html-fallback"] and
            not [_, "--large-results-x11"] and not [_, "--windows-workbench-keys"] and not [_, "--windows-project-workflows"])
        {
            Console.Error.WriteLine("Usage: PowerShellAnalyzer.DesktopSmoke <report-directory> [--workbench-parity | --file-clipboard | --workspace-files | --runspace-tools | --compact-workbench | --html-native | --html-fallback | --large-results-x11 | --windows-workbench-keys | --windows-project-workflows | --native-workspace-navigation | --native-workspace-restart]");
            return 2;
        }

        var contentRoot = Directory.GetCurrentDirectory();
        var reportDirectory = Directory.CreateDirectory(args[0]).FullName;
        var scenario = args.ElementAtOrDefault(1);
        var workspaceKeys = scenario is "--native-workspace-navigation" or "--native-workspace-restart";
        if ((scenario == "--large-results-x11" || workspaceKeys && !OperatingSystem.IsWindows()) && (!OperatingSystem.IsLinux() ||
            Environment.GetEnvironmentVariable("DISPLAY") is not { Length: > 1 } display ||
            Environment.GetEnvironmentVariable("PSA_SMOKE_PRIVATE_X11") != display))
        {
            Console.Error.WriteLine($"Run {scenario} via eng/linux/test-native-keyboard.sh on a private X11 display, or use the Windows workspace scenarios.");
            return 2;
        }
        if ((scenario is "--windows-workbench-keys" or "--windows-project-workflows" || workspaceKeys && OperatingSystem.IsWindows()) &&
            (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess ||
            !Environment.UserInteractive || Environment.GetEnvironmentVariable("PSA_SMOKE_PRIVATE_WINDOWS") != "1"))
        {
            Console.Error.WriteLine($"Run {scenario} in an isolated Windows desktop with PSA_SMOKE_PRIVATE_WINDOWS=1 (injects OS input).");
            return 2;
        }
        using var scratch = new TemporaryProfile();
        Environment.SetEnvironmentVariable("PSA_PROFILE_ROOT", Path.Combine(scratch.Path, "Profile"));
        if (OperatingSystem.IsWindows())
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(scratch.Path, "WebView2"));
        using var host = Host.CreateDefaultBuilder().ConfigureServices(services =>
        {
            services.AddPowerShellAnalyzerApplication();
            services.AddPowerShellAnalyzerInfrastructure(contentRoot);
            services.AddPowerShellAnalyzerPowerShell();
            // This native replay verifies the local provider article even on an offline guest.
            if (scenario == "--runspace-tools")
                services.AddSingleton<IOnlineHelpEnrichmentService>(new OnlineHelpEnrichmentService((_, _) => Task.FromResult(string.Empty)));
        }).Build();
        host.Start();
        WorkbenchApp.Services = host.Services;
        var run = new SmokeRun(reportDirectory, scratch.Path, scenario);
        return AppBuilder.Configure(() => new SmokeApp(run)).UsePlatformDetect().WithInterFont()
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }

    private sealed class TemporaryProfile : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("psa-native-smoke-").FullName;

        public void Dispose()
        {
            for (var attempt = 0; ; attempt++)
            {
                try { Directory.Delete(Path, recursive: true); return; }
                catch (IOException) when (attempt < 10) { Thread.Sleep(100); }
            }
        }
    }
}

internal sealed class SmokeApp(SmokeRun run) : WorkbenchApp
{
    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop || desktop.MainWindow is not MainWindow window)
            throw new InvalidOperationException("The native smoke runner requires a desktop workbench window.");
        window.Width = 1240;
        window.Height = 800;
        window.Opened += (_, _) => Dispatcher.UIThread.Post(async () =>
        {
            var code = await run.ExecuteAsync(window);
            try
            {
                // OnClosed also disposes the model, but an explicit desktop shutdown can
                // end the dispatcher before that asynchronous cleanup releases the profile.
                if (window.DataContext is MainWindowViewModel model)
                    await model.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (Exception error)
            {
                run.ReportShutdownFailure(error);
                code = 1;
            }
            desktop.Shutdown(code);
        });
    }
}

internal sealed partial class SmokeRun(string reportDirectory, string scratch, string? scenario)
{
    private const string InitialOutput = "psa-native-42-Core-FileSystem";
    private const string HtmlDom = "document.getElementById('psa-native-reading')?.textContent ?? ''";
    private readonly Dictionary<string, object> _report = new()
    {
        ["Status"] = "Running",
        ["OS"] = RuntimeInformation.OSDescription,
        ["Architecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
        ["Input"] = "Avalonia routed completion keys, debugger keybindings and automation peers; not OS keyboard injection"
    };

    internal async Task<int> ExecuteAsync(MainWindow window)
    {
        try
        {
            _report["Scenario"] = scenario switch
            {
                "--workbench-parity" => "Workbench parity",
                "--file-clipboard" => "Native file clipboard",
                "--workspace-files" => "Workspace file lifecycle",
                "--runspace-tools" => "Runspace and editor authoring tools",
                "--compact-workbench" => "Compact Explorer, Results and Properties workbench",
                "--html-native" => "Native HTML preview",
                "--html-fallback" => "Structured HTML preview without a web view",
                "--large-results-x11" => "X11 Results and Provider tree keyboard navigation",
                "--windows-workbench-keys" => "Win32 editor, Provider and Results keyboard navigation",
                "--windows-project-workflows" => "Win32 project-wide IntelliSense and captured comparison navigation",
                "--native-workspace-navigation" => "Native workspace navigation and inactive-tab reveal",
                "--native-workspace-restart" => "Native split workspace close and restart",
                _ => "Full desktop smoke"
            };
            Stage("Native workbench");
            var vm = (MainWindowViewModel)window.DataContext!;
            await WaitUntilAsync(() => window.IsVisible && window.TryGetPlatformHandle() is { Handle: var windowHandle } &&
                windowHandle != IntPtr.Zero && vm.SelectedRunspace is not null);
            _report["NativeHost"] = window.TryGetPlatformHandle()?.HandleDescriptor ?? throw new InvalidOperationException("No platform handle");
            var runspace = vm.SelectedRunspace!;
            if (scenario is not null)
            {
                _report["Input"] = "Avalonia routed keys, automation peers and tree selection; not OS keyboard injection";
                if (scenario == "--file-clipboard") await VerifyFileClipboardAsync(window, vm, runspace);
                else if (scenario == "--workspace-files") await VerifyWorkspaceFilesAsync(window, vm, runspace);
                else if (scenario == "--runspace-tools") await VerifyRunspaceToolsAsync(window, vm, runspace);
                else if (scenario == "--compact-workbench") await VerifyCompactWorkbenchAsync(window, vm, runspace);
                else if (scenario is "--html-native" or "--html-fallback") await VerifyHtmlPreviewAsync(window, vm, runspace, scenario == "--html-native");
                else if (scenario == "--large-results-x11") await VerifyLargeResultsX11Async(window, vm, runspace);
                else if (scenario == "--windows-workbench-keys") await VerifyWindowsWorkbenchKeysAsync(window, vm, runspace);
                else if (scenario == "--windows-project-workflows") await VerifyWindowsProjectWorkflowsAsync(window, vm, runspace);
                else if (scenario is "--native-workspace-navigation" or "--native-workspace-restart")
                {
                    var backend = OperatingSystem.IsWindows() ? "win32" : "x11";
                    _report["Input"] = $"OS keyboard input ({backend}); editor and file fixture setup only";
                    if (scenario == "--native-workspace-restart") await VerifyNativeWorkspaceRestartAsync(backend);
                    else await VerifyNativeWorkspaceNavigationAsync(window, vm, runspace, backend);
                }
                else await VerifyWorkbenchParityAsync(window, vm, runspace);
                _report["Status"] = "Passed";
                Stage("Complete");
                return 0;
            }
            var input = FindById<TextBox>(window, "PsaConsoleInput");
            var run = FindById<Button>(window, "PsaConsoleRun");
            var inputValue = Peer<IValueProvider>(input);
            var submit = Peer<IInvokeProvider>(run);

            Stage("Embedded PowerShell console");
            inputValue.SetValue("Microsoft.PowerShell.Utility\\Write-Output ('psa-native-' + (6 * 7) + '-' + $PSVersionTable.PSEdition + '-' + (Microsoft.PowerShell.Management\\Get-Location).Provider.Name)");
            submit.Invoke();
            await WaitUntilAsync(() => !runspace.IsBusy && VisibleOutput(window, InitialOutput));
            _report["ConsoleOutput"] = InitialOutput;

            Stage("Command IntelliSense and Tab acceptance");
            inputValue.SetValue("[string]::IsNullOrEmp");
            input.CaretIndex = input.Text!.Length;
            input.Focus();
            Press(input, Key.Space, PhysicalKey.Space, KeyModifiers.Control);
            await WaitUntilAsync(() => runspace.CommandSuggestions.Any(item => item.Item.CompletionText == "IsNullOrEmpty("));
            Press(input, Key.Tab, PhysicalKey.Tab);
            await WaitUntilAsync(() => input.Text == "[string]::IsNullOrEmpty(");
            _report["Completion"] = input.Text!;
            inputValue.SetValue(string.Empty);

            Stage("Open saved debug fixture");
            var path = Path.Combine(scratch, "StationReading.ps1");
            const string source = "$reading = 40\n$reading += 2\n[pscustomobject]@{ Station = 'North relay'; Reading = $reading; State = 'Nominal' }\n";
            await File.WriteAllTextAsync(path, source);
            using var openTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await vm.OpenDocumentFromPathAsync(path, openTimeout.Token);
            var document = vm.SelectedDocument!;
            await WaitUntilAsync(() => document.SourcePath == path && document.Text == source &&
                window.GetVisualDescendants().OfType<TextEditor>().Any(control => control.Name == "Editor" && control.Text == source));

            Stage("Browse a literal provider path without changing the runspace location");
            var initialLocation = runspace.CurrentLocationPath;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            await WaitUntilAsync(() => runspace.CanBrowseProviderAddress && window.GetVisualDescendants().OfType<TextBox>()
                .Any(control => control.IsEffectivelyVisible && control.Name == "ProviderAddressBox"));
            var address = FindByName<TextBox>(window, "ProviderAddressBox");
            var addressValue = Peer<IValueProvider>(address);
            var go = Peer<IInvokeProvider>(FindByName<Button>(window, "ProviderAddressGo"));
            addressValue.SetValue(scratch);
            go.Invoke();
            await WaitUntilAsync(() => runspace.SelectedProvider?.DisplayPath == scratch &&
                runspace.ProviderChildren.Any(entry => entry.DisplayPath == path));
            var parent = runspace.SelectedProvider;
            addressValue.SetValue(path);
            go.Invoke();
            await WaitUntilAsync(() => runspace.SelectedProvider is { CanOpenInEditor: true } entry && entry.DisplayPath == path);
            Peer<IInvokeProvider>(FindByName<Button>(window, "ProviderAddressUp")).Invoke();
            await WaitUntilAsync(() => ReferenceEquals(runspace.SelectedProvider, parent) && runspace.ProviderChildren.Any(entry => entry.DisplayPath == path));
            var providerBack = Peer<IInvokeProvider>(FindByName<Button>(window, "ProviderAddressBack"));
            providerBack.Invoke();
            await WaitUntilAsync(() => runspace.SelectedProvider?.DisplayPath == path);
            providerBack.Invoke();
            await WaitUntilAsync(() => ReferenceEquals(runspace.SelectedProvider, parent) && runspace.ProviderChildren.Any(entry => entry.DisplayPath == path));
            if (runspace.CurrentLocationPath != initialLocation || !ReferenceEquals(document, vm.SelectedDocument))
                throw new InvalidOperationException("A provider address changed the REPL location or selected source document.");
            await CaptureAsync(window, "native-provider-address.png");
            _report["ProviderAddress"] = new { Leaf = Path.GetFileName(path), UpReusesParent = true, BackRestoresChildren = true, LocationUnchanged = true };
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;

            var editor = window.GetVisualDescendants().OfType<TextEditor>().Single(control => control.Name == "Editor" && control.IsEffectivelyVisible);
            editor.TextArea.Focus();

            Stage("Run only the selected editor expression");
            editor.Select(source.IndexOf("40", StringComparison.Ordinal), 2);
            Press(editor.TextArea, Key.Enter, PhysicalKey.Enter,
                OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            await WaitUntilAsync(() => !runspace.IsBusy && runspace.TranscriptBlocks.Any(block => block.CommandText == "40") &&
                VisibleOutput(window, "40"));
            if (editor.SelectedText != "40" || editor.Text != source)
                throw new InvalidOperationException("Selection execution changed the source or selection");
            _report["SelectedEditorOutput"] = "40";
            editor.Select(0, 0);

            Stage("Step into saved source");
            InvokeKeyBinding(window, Key.F11, PhysicalKey.F11);
            var liveDebugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            await WaitUntilAsync(() => IsStoppedAt(1) && liveDebugger.IsEffectivelyVisible && editor.TextArea.IsKeyboardFocusWithin);
            _report["FirstStopInspector"] = new { DebuggerVisible = true, EditorFocusPreserved = true };

            Stage("Watch a saved script local while stepping");
            InvokeKeyBinding(window, Key.F10, PhysicalKey.F10);
            await WaitUntilAsync(() => IsStoppedAt(2));
            Peer<IInvokeProvider>(FindByName<Button>(window, "DebuggerPaneToolbarButton")).Invoke();
            await WaitUntilAsync(() => window.GetVisualDescendants().OfType<TextBox>()
                .Any(control => control.Name == "WatchExpressionInputBox" && control.IsEffectivelyVisible));
            var watchInput = FindByName<TextBox>(window, "WatchExpressionInputBox");
            Peer<IValueProvider>(watchInput).SetValue("$reading");
            Press(watchInput, Key.Enter, PhysicalKey.Enter);
            await WaitUntilAsync(() => runspace.WatchEntries.SingleOrDefault()?.DisplayValue == "40");
            var watch = runspace.WatchEntries.Single();
            vm.TogglePinWatchEntryCommand.Execute(watch);
            await WaitUntilAsync(() => runspace.PinnedWatchEntries.Contains(watch));
            InvokeKeyBinding(window, Key.F10, PhysicalKey.F10);
            await WaitUntilAsync(() => IsStoppedAt(3) &&
                runspace.DebuggerLocals.Any(local => local.Name.TrimStart('$') == "reading" && local.DisplayValue == "42") &&
                watch.DisplayValue == "42");
            _report["DebuggerLines"] = new[] { 1, 2, 3 };
            _report["DebuggerLocal"] = "reading = 42";
            _report["PinnedWatch"] = new[] { "40", "42" };
            await CaptureAsync(window, "native-debugger.png");

            Stage("Switch between two native debugger stops");
            var firstFrame = runspace.SelectedCallStackFrame;
            await vm.NewRunspaceCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
            var alternate = vm.SelectedRunspace!;
            if (ReferenceEquals(runspace, alternate)) throw new InvalidOperationException("A separate runspace did not open");
            InvokeKeyBinding(window, Key.F11, PhysicalKey.F11);
            await WaitUntilAsync(() => alternate.IsDebuggerStopped && alternate.SelectedCallStackFrame?.FrameInfo.Line == 1);
            var alternateFrame = alternate.SelectedCallStackFrame;

            window.FindControl<MenuItem>("DebuggerSessionsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var sessions = window.OwnedWindows.OfType<DebuggerSessionsWindow>().Single();
            var sessionsModel = (DebuggerSessionsViewModel)sessions.DataContext!;
            await WaitUntilAsync(() => sessions.TryGetPlatformHandle() is { Handle: var handle } && handle != IntPtr.Zero &&
                sessionsModel.Sessions.Count(row => row.IsPaused) == 2);
            var row = sessionsModel.Sessions.Single(row => row.Name == runspace.Name);
            var list = FindByName<ListBox>(sessions, "DebugSessionsList");
            await WaitUntilAsync(() => list.ContainerFromItem(row) is { IsEffectivelyVisible: true });
            Peer<ISelectionItemProvider>(list.ContainerFromItem(row)!).Select();
            await WaitUntilAsync(() => ReferenceEquals(sessionsModel.SelectedSession, row));
            await CaptureAsync(sessions, "native-debug-sessions.png");
            Peer<IInvokeProvider>(FindByName<Button>(sessions, "DebugSessionsReveal")).Invoke();
            await WaitUntilAsync(() => !sessions.IsVisible && ReferenceEquals(vm.SelectedRunspace, runspace) && IsStoppedAt(3));
            if (!ReferenceEquals(firstFrame, runspace.SelectedCallStackFrame) || !alternate.IsDebuggerStopped ||
                !ReferenceEquals(alternateFrame, alternate.SelectedCallStackFrame))
                throw new InvalidOperationException("Routing from Debug Sessions changed a debugger's stopped frame.");
            _report["DebugSessions"] = new { Stops = new[] { row.Location, "StationReading.ps1:1:1" }, Revealed = row.Location };

            vm.SelectedRunspace = alternate;
            InvokeKeyBinding(window, Key.F5, PhysicalKey.F5);
            await WaitUntilAsync(() => !alternate.IsBusy);
            vm.SelectedRunspace = runspace;
            await WaitUntilAsync(() => IsStoppedAt(3));

            Stage("Continue to the typed results grid");
            InvokeKeyBinding(window, Key.F5, PhysicalKey.F5);
            await WaitUntilAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped && runspace.GroupedResultsTreeSource is not null);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await WaitUntilAsync(() => runspace.GroupedResultsTreeSource?.Rows.Count > 0 &&
                runspace.VisibleResultRows.Any(row => row["Station"] == "North relay" && row.GetCapturedChartNumber("Reading") == 42));
            _report["ResultsRows"] = runspace.GroupedResultsTreeSource!.Rows.Count;
            await CaptureAsync(window, "native-results.png");

            Stage("Summarize captured rows in the native results window");
            window.FindControl<MenuItem>("SummarizeGroupedResultsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var summary = window.OwnedWindows.OfType<ResultSummaryWindow>().Single();
            var summaryModel = (ResultSummaryDraft)summary.DataContext!;
            await WaitUntilAsync(() => summary.TryGetPlatformHandle() is { Handle: var handle } && handle != IntPtr.Zero &&
                summaryModel.CanCopy && summaryModel.Rows.Count == 1);
            var aggregate = summaryModel.Rows.Single().Statistics;
            if (summaryModel.Measure?.Key != "Reading" || aggregate is not { Rows: 1, Numbers: 1, Sum.Text: "42", Average.Text: "42" })
                throw new InvalidOperationException("Native captured result statistics did not match the typed result.");
            await CaptureAsync(summary, "native-results-summary.png");
            _report["GroupedResultSummary"] = new { Measure = summaryModel.Measure.Name, aggregate.Rows, Sum = aggregate.Sum.Text };
            Peer<IInvokeProvider>(FindByName<Button>(summary, "SummaryClose")).Invoke();
            await WaitUntilAsync(() => !summary.IsVisible);

            await VerifyInspectorLayoutAsync(window);

            Stage("Browse recorded output without replacing the live results");
            var liveResults = runspace.GroupedResultsTreeSource;
            window.FindControl<MenuItem>("OutputHistoryMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var outputHistory = window.OwnedWindows.OfType<OutputHistoryWindow>().Single();
            var historyModel = (OutputHistoryViewModel)outputHistory.DataContext!;
            var recordedRuns = FindByName<ListBox>(outputHistory, "RecordedRunList");
            await WaitUntilAsync(() => outputHistory.TryGetPlatformHandle() is { Handle: var outputHandle } && outputHandle != IntPtr.Zero &&
                historyModel.SelectedObject?.Members.Any(member => member is { Name: "Reading", Value: "42" }) == true &&
                recordedRuns.ContainerFromItem(historyModel.Runs[^1]) is not null);
            Peer<ISelectionItemProvider>(recordedRuns.ContainerFromItem(historyModel.Runs[^1])!).Select();
            await WaitUntilAsync(() => historyModel.SelectedObject?.Preview == InitialOutput);
            if (!ReferenceEquals(liveResults, runspace.GroupedResultsTreeSource))
                throw new InvalidOperationException("Recorded output replaced the live results grid.");
            _report["OutputHistory"] = new { ArchivedOutput = InitialOutput, LiveResultsUnchanged = true };
            Peer<IInvokeProvider>(FindByName<Button>(outputHistory, "OutputHistoryClose")).Invoke();
            await WaitUntilAsync(() => !outputHistory.IsVisible);

            Stage("Author a stop and tracepoint from the native editor gutter");
            editor.CaretOffset = editor.Document.GetLineByNumber(3).Offset;
            var sourceGutter = editor.TextArea.LeftMargins.OfType<Control>().Single(margin => margin.Name == "EditorMarkerGutter");
            await OpenLineActionAsync("SourceAddStopRule");
            await WaitUntilAsync(() => window.OwnedWindows.OfType<BreakpointConditionWindow>().Any(dialog => dialog.IsVisible));
            var stopEditor = window.OwnedWindows.OfType<BreakpointConditionWindow>().Single(dialog => dialog.IsVisible);
            Peer<IValueProvider>(FindByName<TextBox>(stopEditor, "ConditionInput")).SetValue("$reading -eq 42");
            await CaptureAsync(stopEditor, "native-source-stop-rule.png");
            Peer<IInvokeProvider>(FindByName<Button>(stopEditor, "ApplyConditionButton")).Invoke();
            await WaitUntilAsync(() => !stopEditor.IsVisible && runspace.Breakpoints.Any(point => point.Condition == "$reading -eq 42"));
            var stopRule = runspace.Breakpoints.Single(point => point.Line == 3);
            await OpenLineActionAsync("SourceAddTracepoint");
            await WaitUntilAsync(() => window.OwnedWindows.OfType<TracepointWindow>().Any(dialog => dialog.IsVisible));
            var traceEditor = window.OwnedWindows.OfType<TracepointWindow>().Single(dialog => dialog.IsVisible);
            Peer<IValueProvider>(FindByName<TextBox>(traceEditor, "TracepointMessageInput")).SetValue("Native source trace");
            Peer<IValueProvider>(FindByName<TextBox>(traceEditor, "TracepointVariablesInput")).SetValue("reading");
            Peer<IInvokeProvider>(FindByName<Button>(traceEditor, "ApplyTracepointButton")).Invoke();
            await WaitUntilAsync(() => !traceEditor.IsVisible && document.MixedBreakpointLines.SequenceEqual([3]));
            InvokeKeyBinding(window, Key.F5, PhysicalKey.F5);
            await WaitUntilAsync(() => IsStoppedAt(3) && runspace.TraceCaptures.Any(point => point.Description == "Native source trace" &&
                point.Values.Any(value => value.DisplayValue == "42")));
            if (stopRule.HitCount != 1 || runspace.Breakpoints.Single(point => point.IsTracepoint).HitCount != 1)
                throw new InvalidOperationException("The stop and tracepoint did not stay independent.");
            await CaptureAsync(window, "native-source-mixed-rules.png");
            _report["SourceRule"] = new { Line = 3, Condition = stopRule.Condition, TraceValue = 42 };
            InvokeKeyBinding(window, Key.F5, PhysicalKey.F5);
            await WaitUntilAsync(() => !runspace.IsBusy);

            async Task OpenLineActionAsync(string name)
            {
                editor.TextArea.Focus();
                Press(editor.TextArea, Key.F9, PhysicalKey.F9, KeyModifiers.Alt);
                await WaitUntilAsync(() => sourceGutter.ContextMenu?.IsOpen == true);
                var menu = sourceGutter.ContextMenu!;
                menu.Items.OfType<MenuItem>().Single(item => item.Name == name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
            }

            Stage("Split the source editor and restore the native workbench layout");
            editor.CaretOffset = 0;
            var toggleEditorSplit = Peer<IInvokeProvider>(FindByName<Button>(window, "DocumentSplitButton"));
            toggleEditorSplit.Invoke();
            await WaitUntilAsync(() => EditorPanes().Length == 2 && EditorPanes()[1].TextArea.IsFocused);
            var secondEditor = EditorPanes()[1];
            secondEditor.CaretOffset = source.IndexOf("[pscustomobject]", StringComparison.Ordinal);
            if (!ReferenceEquals(editor.Document, secondEditor.Document) || editor.CaretOffset != 0 || document.CaretLine != 3)
                throw new InvalidOperationException("The second native pane does not share the buffer or own its caret.");
            await CaptureAsync(window, "native-editor-split.png");
            var center = window.FindControl<Grid>("CenterWorkbenchGrid")!;
            var runspacePane = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var editorPane = window.FindControl<DocumentAreaView>("DocumentArea")!;
            var preferredHeight = center.RowDefinitions[2].Height;
            var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            Press(secondEditor.TextArea, Key.Down, PhysicalKey.ArrowDown, modifier | KeyModifiers.Alt);
            await WaitUntilAsync(() => !runspacePane.IsEffectivelyVisible && Math.Abs(editorPane.Bounds.Height - center.Bounds.Height) < 1);
            Press(secondEditor.TextArea, Key.P, PhysicalKey.P, modifier);
            await WaitUntilAsync(() => runspacePane.IsEffectivelyVisible && input.IsFocused);
            if (center.RowDefinitions[2].Height != preferredHeight || EditorPanes().Length != 2)
                throw new InvalidOperationException("Restoring both panes changed the editor split or preferred height.");
            toggleEditorSplit.Invoke();
            await WaitUntilAsync(() => EditorPanes().Length == 1);
            _report["EditorLayout"] = new { SharedBuffer = true, IndependentCaret = true, RestoredHeight = true };

            Stage("Configure a native variable write rule and stop only on its second assignment");
            window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitUntilAsync(() => window.OwnedWindows.OfType<BreakpointsWindow>().Any(manager => manager.IsVisible));
            var namedManager = window.OwnedWindows.OfType<BreakpointsWindow>().Single(manager => manager.IsVisible);
            FindByName<ComboBox>(namedManager, "BreakpointKindPicker").SelectedIndex = 1;
            Peer<IValueProvider>(FindByName<TextBox>(namedManager, "BreakpointTargetInput")).SetValue("$psaNativeReading");
            Peer<IInvokeProvider>(FindByName<Button>(namedManager, "AddBreakpointButton")).Invoke();
            var namedEditButton = FindByName<Button>(namedManager, "EditBreakpointConditionButton");
            var namedGrid = FindByName<DataGrid>(namedManager, "BreakpointGrid");
            await WaitUntilAsync(() => namedGrid.SelectedItem is BreakpointViewModel { Trigger: "$psaNativeReading" } && namedEditButton.IsEffectivelyEnabled);
            var namedRule = (BreakpointViewModel)namedGrid.SelectedItem!;
            Peer<IInvokeProvider>(namedEditButton).Invoke();
            await WaitUntilAsync(() => namedManager.OwnedWindows.OfType<BreakpointConditionWindow>().Any(dialog => dialog.IsVisible));
            var namedEditor = namedManager.OwnedWindows.OfType<BreakpointConditionWindow>().Single(dialog => dialog.IsVisible);
            Peer<IValueProvider>(FindByName<TextBox>(namedEditor, "ConditionInput")).SetValue("$psaNativeReading -eq 42");
            FindByName<ComboBox>(namedEditor, "HitModePicker").SelectedIndex = 1;
            Peer<IValueProvider>(FindByName<TextBox>(namedEditor, "HitCountInput")).SetValue("2");
            await CaptureAsync(namedEditor, "native-variable-stop-rule.png");
            Peer<IInvokeProvider>(FindByName<Button>(namedEditor, "ApplyConditionButton")).Invoke();
            await WaitUntilAsync(() => !namedEditor.IsVisible && namedRule.Condition == "$psaNativeReading -eq 42" && namedRule.HitFilter?.Count == 2);
            namedManager.Close();
            inputValue.SetValue("$psaNativeReading = 41; $psaNativeReading = 42; $psaNativeReading = 43; $psaNativeReading");
            submit.Invoke();
            await WaitUntilAsync(() => runspace.IsDebuggerStopped && runspace.DebuggerStopReason == "Variable breakpoint (Write): $psaNativeReading");
            if (namedRule.HitCount != 2)
                throw new InvalidOperationException("The native variable rule stopped on the wrong write.");
            _report["VariableStopRule"] = new { Variable = namedRule.Trigger, Hit = namedRule.HitCount, Condition = namedRule.Condition };
            InvokeKeyBinding(window, Key.F5, PhysicalKey.F5);
            await WaitUntilAsync(() => !runspace.IsBusy && namedRule.HitCount == 3 && runspace.ResultRows.Contains(43));

            Stage("Render HTML and replace it in the native WebView");
            await VerifyHtmlAsync(runspace, "North relay 42");
            await VerifyHtmlAsync(runspace, "Updated relay 43");

            Stage("Restore each runspace's rendered HTML");
            vm.SelectedRunspace = alternate;
            await VerifyHtmlAsync(alternate, "Second runspace 17");
            vm.SelectedRunspace = runspace;
            if (runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.Html)
                throw new InvalidOperationException("The first runspace lost its selected HTML tab");
            await AssertRenderedHtmlAsync(window, "Updated relay 43");
            vm.SelectedRunspace = alternate;
            await AssertRenderedHtmlAsync(window, "Second runspace 17");
            _report["HtmlDom"] = new[] { "North relay 42", "Updated relay 43", "Second runspace 17" };
            _report["HtmlRunspaceRoundTrip"] = true;

            Stage("Render one page from ConvertTo-Html's streamed output");
            inputValue.SetValue("[pscustomobject]@{ Station = 'Native relay'; Reading = 58 } | ConvertTo-Html; 'outside the report'");
            submit.Invoke();
            await WaitUntilAsync(() => !alternate.IsBusy && alternate.HtmlDocumentContent.Contains("Native relay", StringComparison.Ordinal));
            await AssertRenderedHtmlAsync(window, "Native relay|58",
                "Array.from(document.querySelectorAll('table tr:last-child td')).map(cell => cell.textContent).join('|')");
            if (alternate.HtmlDocumentContent.Contains("outside the report", StringComparison.Ordinal))
                throw new InvalidOperationException("A plain pipeline result replaced or contaminated the HTML report");
            _report["StreamedHtmlTableRow"] = "Native relay | 58";

            Stage("Diagnose script body behind a multiline versioned module preamble");
            alternate.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
            vm.AutoParse = true;
            var dependencyFile = Path.Combine(scratch, "PinnedRelay.ps1");
            const string dependencySource = "using `\r\nmodule @{\r\n    ModuleName = 'PsaNativeAbsentModule'\r\n" +
                "    RequiredVersion = '1.0.0'\r\n}\r\n\r\n#region @1 Relay diagnostics\r\nWrite-Output @\r\n#endregion\r\n";
            await File.WriteAllTextAsync(dependencyFile, dependencySource);
            await vm.OpenDocumentFromPathAsync(dependencyFile);
            await WaitUntilAsync(() => vm.SelectedDocument is { SourcePath: var dependencyPath } draft && dependencyPath == dependencyFile &&
                draft.ParseSummary.StartsWith("Syntax only", StringComparison.Ordinal) && draft.ParseIssues.Count == 1);
            var issue = vm.SelectedDocument!.ParseIssues.Single();
            if (issue.Line != 8 || issue.Column != 14 || issue.StartOffset != dependencySource.LastIndexOf('@'))
                throw new InvalidOperationException("The dependency preamble changed the original diagnostic coordinates.");
            await CaptureAsync(window, "native-versioned-dependency-diagnostic.png");
            _report["VersionedDependencyDiagnostics"] = new { issue.Line, issue.Column, issue.StartOffset, SyntaxOnly = true };

            await VerifyOwnedDebuggerAsync(window, vm);
            await VerifyExplorerTransferAsync(window, vm);

            _report["Status"] = "Passed";
            Stage("Complete");
            return 0;

            TextEditor[] EditorPanes() => window.GetVisualDescendants().OfType<TextEditor>()
                .Where(control => control.Name == "Editor" && control.IsEffectivelyVisible).ToArray();

            bool IsStoppedAt(int line) => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame?.FrameInfo is { } frame &&
                frame.Line == line && frame.ScriptPath == path && document.CurrentExecutionLine == line;

            async Task VerifyHtmlAsync(RunspaceTabViewModel tab, string expected)
            {
                inputValue.SetValue($"'<h1 id=\"psa-native-reading\">{expected}</h1>' | Out-PSAHtml");
                submit.Invoke();
                await WaitUntilAsync(() => !tab.IsBusy && tab.HtmlDocumentContent.Contains(expected, StringComparison.Ordinal));
                tab.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
                await AssertRenderedHtmlAsync(window, expected);
            }
        }
        catch (Exception error)
        {
            _report["Status"] = "Failed";
            _report["Error"] = error.ToString();
            WriteReport();
            Console.Error.WriteLine($"Desktop smoke failed at {_report["Stage"]}: {error.Message}");
            return 1;
        }
    }

    private async Task AssertRenderedHtmlAsync(Window window, string expected, string script = HtmlDom)
    {
        NativeWebView? native = null;
        await WaitUntilAsync(() =>
        {
            native = window.GetVisualDescendants().OfType<NativeWebView>().FirstOrDefault(web => web.IsEffectivelyVisible ||
                web.AdapterInfo is DetailedWebViewAdapterInfo { UnavailableReason: not null });
            if (native?.AdapterInfo is DetailedWebViewAdapterInfo { UnavailableReason: not null } adapter)
                throw new InvalidOperationException($"Native WebView unavailable: {adapter.UnavailableReason}");
            // Offscreen adapters can render and run scripts without a native child window.
            return native is { Bounds.Width: > 0, Bounds.Height: > 0 } && native.TryGetPlatformHandle() is not null;
        });
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            var content = await native!.InvokeScript(script).WaitAsync(TimeSpan.FromSeconds(5));
            if (content?.Trim('"') == expected)
            {
                _report["WebView"] = native.TryGetPlatformHandle()?.HandleDescriptor ?? "Native view";
                _report["WebViewAdapter"] = native.AdapterInfo?.ToString() ?? "Unknown";
                return;
            }
            await Task.Delay(50);
        }
        throw new InvalidOperationException($"The native WebView did not render '{expected}'");
    }

    private void Stage(string name)
    {
        _report["Stage"] = name;
        Console.WriteLine(name);
        WriteReport();
    }

    private void WriteReport() => File.WriteAllText(Path.Combine(reportDirectory, "desktop-smoke.json"),
        JsonSerializer.Serialize(_report, new JsonSerializerOptions { WriteIndented = true }));

    internal void ReportShutdownFailure(Exception error)
    {
        _report["Status"] = "Failed";
        _report["ShutdownError"] = error.ToString();
        WriteReport();
        Console.Error.WriteLine($"Desktop smoke cleanup failed: {error.Message}");
    }

    private async Task CaptureAsync(Window window, string name)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        using var image = new RenderTargetBitmap(new((int)window.Bounds.Width, (int)window.Bounds.Height));
        image.Render(window);
        image.Save(Path.Combine(reportDirectory, name), PngBitmapEncoderOptions.Default);
    }

    private static bool VisibleOutput(Window window, string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(output =>
        output.IsEffectivelyVisible && AutomationProperties.GetAutomationId(output) == "PsaConsoleOutput" && output.Text?.Trim() == text);

    private static T FindById<T>(Window window, string id) where T : Control => window.GetVisualDescendants().OfType<T>()
        .Single(control => AutomationProperties.GetAutomationId(control) == id && control.IsEffectivelyVisible);

    private static T FindByName<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>()
        .Single(control => control.Name == name && control.IsEffectivelyVisible);

    private static T Peer<T>(Control control) where T : class => ControlAutomationPeer.CreatePeerForElement(control).GetProvider<T>()
        ?? throw new InvalidOperationException($"{control.Name} has no {typeof(T).Name} automation provider.");

    private static void Press(InputElement target, Key key, PhysicalKey physical, KeyModifiers modifiers = KeyModifiers.None) => target.RaiseEvent(
        new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, PhysicalKey = physical, KeyModifiers = modifiers });

    private static void InvokeKeyBinding(Window window, Key key, PhysicalKey physical)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, PhysicalKey = physical };
        window.KeyBindings.Single(binding => binding.Gesture?.Matches(args) == true).TryHandle(args);
        if (!args.Handled) throw new InvalidOperationException($"Workbench keybinding {key} was not enabled.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? failure = null)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException(failure?.Invoke() ?? "The expected workbench state did not arrive.");
            await Task.Delay(50);
        }
    }
}
