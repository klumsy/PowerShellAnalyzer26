using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class CommandBuilderWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    internal Func<string, CancellationToken, Task<CommandSignatureHelp?>>? ReadSignature { get; init; }
    internal Func<bool>? IsContextCurrent { get; init; }
    internal bool CanReplaceCommand { get; init; }

    public CommandBuilderWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            LoadCommandDraftButton.IsVisible = CanReplaceCommand;
            CommandNameBox.Focus();
        };
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    private async void OnCommandNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        await LoadParametersAsync();
    }

    private async void OnLoadClick(object? sender, RoutedEventArgs e) => await LoadParametersAsync();

    private async Task LoadParametersAsync()
    {
        if (DataContext is not CommandBuilderViewModel { IsWorking: false } model || !IsVisible || ReadSignature is null)
            return;
        var name = model.CommandName.Trim();
        if (!IsCommandName(name))
        {
            model.SetSignature(null, "Enter one command name or alias, without arguments.");
            CommandNameBox.Focus();
            return;
        }
        if (IsContextCurrent?.Invoke() != true)
        {
            model.SetSignature(null, "The runspace changed. Reopen Build Command.");
            return;
        }

        var token = _lifetime.Token;
        model.SetSignature(null, "Reading loaded metadata...");
        model.IsWorking = true;
        try
        {
            var signature = await ReadSignature(name, token);
            if (token.IsCancellationRequested || !IsVisible || name != model.CommandName.Trim()) return;
            if (IsContextCurrent?.Invoke() != true)
                model.SetSignature(null, "The runspace changed. Reopen Build Command.");
            else if (signature is not { IsMethodSignature: false, Source: CommandSignatureSource.Runspace, Signatures.Count: > 0 and <= 64 } ||
                signature.Signatures.Any(set => set.Parameters.Count > 128) || signature.InvocationName != name)
                model.SetSignature(null, "No supported metadata. Use a loaded cmdlet, function, or alias.");
            else
                model.SetSignature(signature, "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            model.IsWorking = false;
            if (IsVisible && !token.IsCancellationRequested)
            {
                if (model.HasSignature) ParameterSetsBox.Focus();
                else CommandNameBox.Focus();
            }
        }
    }

    private async void OnLoadDraftClick(object? sender, RoutedEventArgs e)
    {
        if (CanReplaceCommand) await SubmitAsync(openScript: false);
    }

    private async void OnOpenScriptClick(object? sender, RoutedEventArgs e) => await SubmitAsync(openScript: true);

    private async Task SubmitAsync(bool openScript)
    {
        if (DataContext is not CommandBuilderViewModel { CanSubmit: true, Signature: { } reviewed, SelectedSet: { } reviewedSet } model ||
            reviewed.InvocationName is not { } name || ReadSignature is null || !IsVisible)
            return;
        if (IsContextCurrent?.Invoke() != true)
        {
            model.SetSignature(null, "The runspace changed. Reopen Build Command.");
            return;
        }

        var token = _lifetime.Token;
        var preview = model.Preview;
        model.IsWorking = true;
        model.SetStatus("Rechecking the reviewed parameter set...");
        try
        {
            var current = await ReadSignature(name, token);
            if (token.IsCancellationRequested || !IsVisible) return;
            if (IsContextCurrent?.Invoke() != true)
                model.SetSignature(null, "The runspace changed. Reopen Build Command.");
            else if (!ReferenceEquals(model.SelectedSet, reviewedSet) || preview != model.Preview ||
                current is not { Source: CommandSignatureSource.Runspace, IsMethodSignature: false } ||
                current.InvocationName != name || current.CommandName != reviewed.CommandName || current.ModuleName != reviewed.ModuleName ||
                !current.Signatures.Any(set => set.Name == reviewedSet.Name && set.IsDefault == reviewedSet.IsDefault &&
                    set.Parameters.SequenceEqual(reviewedSet.Parameters)))
                model.SetSignature(null, "The reviewed command changed. Load its parameters again.");
            else
                Close(new CommandBuilderResult(preview, openScript));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { model.IsWorking = false; }
    }

    private static bool IsCommandName(string name)
    {
        if (name.Length is 0 or > 160) return false;
        if (name is "?" or "%") return true;
        var parts = name.Split('\\');
        return parts.Length is 1 or 2 && parts.Select((part, index) => part.Length != 0 &&
            (char.IsLetter(part[0]) || part[0] == '_') &&
            part.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' || ch == '.' && parts.Length == 2 && index == 0)).All(valid => valid);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}

internal sealed record CommandBuilderResult(string Text, bool OpenScript);
