using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerLocalValueWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<string, CancellationToken, Task<string?>>? _apply;

    public DebuggerLocalValueWindow()
    {
        InitializeComponent();
        VariableInput.TextChanged += (_, _) => VariableError.IsVisible = false;
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                VariableInput.Focus();
                VariableInput.SelectAll();
            }
        }, DispatcherPriority.Input);
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    internal DebuggerLocalValueWindow(DebuggerVariableViewModel local, DebuggerCallStackFrameViewModel frame,
        Func<string, CancellationToken, Task<string?>> apply) : this()
    {
        _apply = apply;
        VariableName.Text = "$" + local.Name;
        var scope = frame.FunctionName == "<ScriptBlock>" && frame.Source is { } source
            ? $"{Path.GetFileName(source.FilePath)}:{source.Line}"
            : frame.FunctionName;
        VariableContext.Text = $"{local.TypeName}  /  {scope}";
        ToolTip.SetTip(VariableContext, frame.SourceToolTip);
        ConfigureInput(local.RawValue, local.DisplayValue);
    }

    internal DebuggerLocalValueWindow(InspectorNestedNoteDraft draft, Func<string, CancellationToken, Task<string?>> apply) : this()
    {
        _apply = apply;
        Title = "Set Property Value";
        VariableName.Text = draft.Path;
        ToolTip.SetTip(VariableName, draft.Path);
        VariableContext.Text = $"{draft.TypeName}  /  {(draft.IsPausedLocal ? "Paused local property" : "Live stored property")}";
        VariableFormat.Text = "Enter a literal, not an expression.";
        Avalonia.Automation.AutomationProperties.SetName(VariableInput, "New property value");
        Avalonia.Automation.AutomationProperties.SetName(VariableError, "Property value error");
        ConfigureInput(draft.Original, draft.Text);
        VariableFormat.Text += " Other references to this same object will see the change.";
    }

    internal DebuggerLocalValueWindow(OwnedScriptDebuggerViewModel.LocalEdit edit,
        Func<string, CancellationToken, Task<string?>> apply) : this()
    {
        _apply = apply;
        VariableName.Text = "$" + edit.Value.Name;
        VariableContext.Text = $"{edit.Value.TypeName}  /  {edit.Capture.Frame.SourceLabel}";
        ToolTip.SetTip(VariableContext, edit.Capture.Frame.SourceTip);
        ConfigureInput(edit.Value.RawValue, edit.Value.DisplayValue);
    }

    private void ConfigureInput(object? original, string value)
    {
        VariableInput.AcceptsReturn = original is string;
        if (VariableInput.AcceptsReturn)
        {
            VariableInput.MinHeight = 62;
        }
        VariableInput.Text = value;
        VariableFormat.Text = original switch
        {
            DateTime or DateTimeOffset => "Use the full ISO 8601 value shown, including seconds and any offset.",
            TimeSpan => "Use hh:mm:ss, or d.hh:mm:ss for a duration of one day or more.",
            Guid => "Use the hyphenated GUID format shown above.",
            _ => VariableFormat.Text
        };
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_apply is null || !ApplyLocalValueButton.IsEnabled)
        {
            return;
        }

        ApplyLocalValueButton.IsEnabled = false;
        VariableInput.IsEnabled = false;
        var token = _lifetime.Token;
        string? error;
        try
        {
            error = await _apply(VariableInput.Text ?? string.Empty, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (InvalidOperationException exception)
        {
            error = exception.Message;
        }

        if (!IsVisible)
        {
            return;
        }
        if (error is null)
        {
            Close();
            return;
        }

        VariableError.Text = error;
        VariableError.IsVisible = true;
        ApplyLocalValueButton.IsEnabled = true;
        VariableInput.IsEnabled = true;
        VariableInput.Focus();
    }
}
