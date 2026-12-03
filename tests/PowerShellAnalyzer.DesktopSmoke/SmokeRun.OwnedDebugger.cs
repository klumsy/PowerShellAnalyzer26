using Avalonia;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyInspectorLayoutAsync(MainWindow window)
    {
        Stage("Keep the native Properties fields aligned while filtering and resizing");
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        if (!inspector.IsEffectivelyVisible)
            Invoke(window, "PropertiesToolbarButton");
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var clear = inspector.FindControl<Button>("InspectorClearPropertyFilter")!;
        var pane = window.FindControl<Border>("InspectorPane")!;
        var oldWidth = pane.Bounds.Width;
        try
        {
            window.SetInspectorPaneWidth(220);
            await WaitUntilAsync(() => picker.IsEffectivelyVisible && picker.Bounds.Width is > 170 and < 230);
            var narrow = AssertAligned();
            Peer<IValueProvider>(filter).SetValue("Reading");
            await WaitUntilAsync(() => clear.IsEffectivelyVisible && clear.Bounds.Width > 0);
            AssertAligned();
            window.SetInspectorPaneWidth(360);
            await WaitUntilAsync(() => picker.Bounds.Width > narrow + 100);
            var wide = AssertAligned();
            if (!new Rect(filter.Bounds.Size).Contains(new Rect(clear.TranslatePoint(default, filter)!.Value, clear.Bounds.Size)))
                throw new InvalidOperationException("The Properties Clear action escaped the filter field.");
            await CaptureAsync(window, "native-properties-alignment.png");
            Invoke(inspector, "InspectorClearPropertyFilter");
            await WaitUntilAsync(() => string.IsNullOrEmpty(filter.Text) && filter.IsKeyboardFocusWithin);
            AssertAligned();
            _report["PropertiesLayout"] = new { NarrowWidth = narrow, WideWidth = wide, EdgesAligned = true, ClearRetainedFocus = true };
        }
        finally
        {
            window.SetInspectorPaneWidth(oldWidth);
        }

        double AssertAligned()
        {
            var a = picker.TranslatePoint(default, inspector)!.Value.X;
            var b = filter.TranslatePoint(default, inspector)!.Value.X;
            if (Math.Abs(a - b) > 1 || Math.Abs(a + picker.Bounds.Width - b - filter.Bounds.Width) > 1)
                throw new InvalidOperationException("The Properties picker and filter did not share left and right edges.");
            return picker.Bounds.Width;
        }
    }

    private async Task VerifyOwnedDebuggerAsync(MainWindow window, MainWindowViewModel vm)
    {
        Stage("Open the private debugger at a copied breakpoint");
        const string source = """
            function Read-Relay {
                param([ValidateSet('North Ridge', 'Harbor')][string]$Site)
                "Caller selected: $Site"
            }
            function Read-Cabinet {
                param([ValidateSet('North Cabinet')][string]$Site)
                "Callee selected: $Site"
            }
            function Invoke-RelayProbe {
                Set-Alias ShowProbe Read-Cabinet
                $stations = [ordered]@{ 'east/relay' = [pscustomobject]@{ Reading = 41; State = 'Ready' } }
                "East relay: $($stations['east/relay'].Reading)" # smoke-edit-stop
            }
            function Invoke-RelayVisit {
                Set-Alias ShowProbe Read-Relay
                Invoke-RelayProbe
            }
            Invoke-RelayVisit
            """;
        const string expression = "$stations['east/relay'].Reading";
        var breakpointLine = Array.FindIndex(source.Split('\n'), line => line.TrimEnd().EndsWith("# smoke-edit-stop", StringComparison.Ordinal)) + 1;
        if (breakpointLine == 0) throw new InvalidOperationException("Missing nested edit breakpoint marker.");
        var file = Path.Combine(scratch, "RelayReview.ps1");
        await File.WriteAllTextAsync(file, source);
        await vm.OpenDocumentFromPathAsync(file);
        vm.SelectedDocument!.CaretLine = breakpointLine;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var owned = window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>().Single();
        var debugger = (OwnedScriptDebuggerViewModel)owned.DataContext!;
        owned.Width = owned.MinWidth;
        owned.Height = owned.MinHeight;
        await WaitUntilAsync(() => HasNativeHandle(owned));
        Invoke(owned, "OwnedDebugLaunch");
        await WaitUntilAsync(() => debugger.CanResume);
        Invoke(owned, "OwnedDebugContinue");
        await WaitUntilAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == breakpointLine);
        if (!debugger.Locals.Any(local => local.Name == "stations" && local.Structure?.Members is [{ Children.Count: > 0 }]))
            throw new InvalidOperationException("The fixture stopped before capturing the structured local.");
        var stop = debugger.StopId;
        var caller = debugger.Frames.Single(frame => !frame.IsActive && frame.HasVerifiedLocalScope &&
            frame.Name == "Invoke-RelayVisit");

        Stage("Complete and evaluate a static choice in the private caller frame");
        var frames = FindByName<DataGrid>(owned, "OwnedDebugFrames");
        frames.SelectedItem = caller;
        await WaitUntilAsync(() => debugger.IsInspectingCaller && ReferenceEquals(debugger.SelectedFrame, caller));
        debugger.IsImmediatePaneOpen = true;
        await WaitUntilAsync(() => owned.FindControl<TextBox>("OwnedDebugImmediateInput")?.IsEffectivelyVisible == true);
        var input = FindByName<TextBox>(owned, "OwnedDebugImmediateInput");
        Peer<IValueProvider>(input).SetValue("ShowProbe -Site 'NorStale'");
        input.CaretIndex = "ShowProbe -Site 'Nor".Length;
        input.Focus();
        Press(input, Key.Space, PhysicalKey.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => debugger.ImmediateSuggestions is [{ Item.Kind: CompletionKind.ParameterValue,
            Item.CompletionText: "'North Ridge'" }] && owned.FindControl<Popup>("OwnedDebugImmediateSuggestions")?.IsOpen == true);
        await CaptureAsync(owned, "native-owned-caller-completion.png");
        Press(input, Key.Tab, PhysicalKey.Tab);
        await WaitUntilAsync(() => input.Text == "ShowProbe -Site 'North Ridge'");
        if (debugger.StopId != stop || debugger.ImmediateTranscript.Length != 0 || !ReferenceEquals(debugger.SelectedFrame, caller))
            throw new InvalidOperationException("Accepting an argument choice executed the draft or changed the stop.");
        Press(input, Key.Enter, PhysicalKey.Enter);
        await WaitUntilAsync(() => debugger.CanResume && debugger.ImmediateTranscript.Contains("Caller selected: North Ridge", StringComparison.Ordinal));
        _report["OwnedCallerArgument"] = new { Inserted = "'North Ridge'", AfterExplicitEnter = "Caller selected: North Ridge", SameStop = debugger.StopId == stop };
        debugger.IsImmediatePaneOpen = false;
        Invoke(owned, "OwnedDebugGoToExecution");
        await WaitUntilAsync(() => debugger.SelectedFrame is { IsActive: true, HasVerifiedLocalScope: true },
            () => "The execution-frame action did not restore the verified active frame.");

        Stage("Edit a nested property and refresh the pinned Watch at the same stop");
        Invoke(owned, "OwnedDebugWatchTab");
        await WaitUntilAsync(() => owned.FindControl<TextBox>("OwnedDebugWatchExpression")?.IsEffectivelyVisible == true);
        var watchInput = FindByName<TextBox>(owned, "OwnedDebugWatchExpression");
        Peer<IValueProvider>(watchInput).SetValue(expression);
        await WaitUntilAsync(() => debugger.WatchExpression == expression && debugger.CanSubmitWatchInput,
            () => "The Watch input did not bind the supplied expression.");
        Press(watchInput, Key.Enter, PhysicalKey.Enter);
        await WaitUntilAsync(() => debugger.Watches is [{ Value: "41" }],
            () => $"Expected the initial captured Watch 41, got [{string.Join(", ", debugger.Watches.Select(row => $"{row.State}: {row.Value}"))}].");
        var watch = debugger.Watches.Single();
        Invoke(owned, "OwnedDebugPinWatch");
        await WaitUntilAsync(() => watch.IsPinned);
        Invoke(owned, "OwnedDebugLocalsTab");
        await WaitUntilAsync(() => owned.FindControl<TextBox>("OwnedDebugLocalsFilter")?.IsEffectivelyVisible == true);
        var filter = FindByName<TextBox>(owned, "OwnedDebugLocalsFilter");
        Peer<IValueProvider>(filter).SetValue("stations");
        await WaitUntilAsync(() => debugger.VisibleLocals is [{ Name: "stations" }]);
        var local = debugger.VisibleLocals.Single();
        var locals = FindByName<DataGrid>(owned, "OwnedDebugLocals");
        locals.SelectedItem = local;
        await WaitUntilAsync(() => ReferenceEquals(debugger.SelectedLocal, local));
        Invoke(owned, "OwnedDebugViewLocalButton");
        var flyout = (Flyout)owned.Resources["OwnedDebugLocalValueFlyout"]!;
        var content = (Control)flyout.Content!;
        await WaitUntilAsync(() => flyout.IsOpen);
        var tree = FindByName<TreeView>(content, "OwnedDebugCapturedMembers");
        var station = local.Structure!.Members.Single();
        await WaitUntilAsync(() => tree.ContainerFromItem(station) is TreeViewItem);
        ((TreeViewItem)tree.ContainerFromItem(station)!).IsExpanded = true;
        var member = station.Children.Single(row => row.Name == "Reading");
        await WaitUntilAsync(() => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row =>
            row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, member)));
        tree.SelectedItem = member;
        Invoke(content, "OwnedDebugSetLocalMember");
        await WaitUntilAsync(() => owned.OwnedWindows.OfType<DebuggerLocalValueWindow>().Any(HasNativeHandle));
        var modal = owned.OwnedWindows.OfType<DebuggerLocalValueWindow>().Single();
        var value = FindByName<TextBox>(modal, "VariableInput");
        await WaitUntilAsync(() => value.IsKeyboardFocusWithin);
        if (modal.Title != "Set Property Value" || value.SelectedText != "41")
            throw new InvalidOperationException("The modal did not focus and select the original typed value.");
        var edit = Peer<IValueProvider>(value);
        edit.SetValue("40 + 2");
        Invoke(modal, "ApplyLocalValueButton");
        await WaitUntilAsync(() => modal.FindControl<TextBlock>("VariableError")?.IsVisible == true);
        if (watch.Value != "41") throw new InvalidOperationException("An invalid literal changed the Watch.");
        edit.SetValue("42");
        await CaptureAsync(modal, "native-owned-set-property.png");
        Invoke(modal, "ApplyLocalValueButton");
        await WaitUntilAsync(() => !modal.IsVisible && watch.Value == "42" && debugger.CanResume);
        if (debugger.StopId != stop || debugger.SelectedFrame?.Line != breakpointLine ||
            !ReferenceEquals(locals.SelectedItem, debugger.SelectedLocal) ||
            debugger.SelectedLocal?.Structure?.Members.Single().Children.Single(row => row.Name == "Reading").Value != "42")
            throw new InvalidOperationException("The property editor did not preserve the exact stop and selected local.");
        Invoke(owned, "OwnedDebugWatchTab");
        await CaptureAsync(owned, "native-owned-pinned-watch.png");
        Invoke(owned, "OwnedDebugContinue");
        await WaitUntilAsync(() => debugger.Status == "Completed" && debugger.Output.Contains("East relay: 42", StringComparison.Ordinal));
        _report["OwnedNestedEdit"] = new { Property = expression, Original = "41", UpdatedWatch = "42", ResumedOutput = "East relay: 42" };
        owned.Close();
    }

    private static bool HasNativeHandle(Window window) => window.IsVisible &&
        window.TryGetPlatformHandle() is { Handle: var handle } && handle != IntPtr.Zero;

    private static void Invoke(Control root, string name) => Peer<IInvokeProvider>(FindByName<Button>(root, name)).Invoke();
}
