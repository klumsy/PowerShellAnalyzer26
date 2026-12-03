using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private HostPromptRequest? _displayedHostPrompt;
    private Control? _hostPromptFocusOrigin;

    internal bool RouteRawHostKeyDown(KeyEventArgs e) => RunspaceHostPrompt.RouteRawKeyDown(e, beforeEnterTracking: true);

    private void ConfigureHostPrompt()
    {
        SizeChanged += (_, args) => RunspaceHostPrompt.SetChoiceSearchSurfaceHeight(args.NewSize.Height);
        RunspaceHostPrompt.SubmitPrompt = (prompt, response) =>
            GetPromptOwner(prompt)?.Session.TryReplyToHostPrompt(prompt.Id, response) == true;
        RunspaceHostPrompt.StopPromptAsync = prompt =>
            GetPromptOwner(prompt)?.Session.TryCancelHostPromptAsync(prompt.Id) ?? Task.FromResult(false);
    }

    private RunspaceTabViewModel? GetPromptOwner(HostPromptRequest prompt) =>
        _trackedRunspace is { PendingHostPrompt: { } pending } runspace && ReferenceEquals(pending, prompt) &&
        ReferenceEquals(_viewModel?.SelectedRunspace, runspace) && ReferenceEquals(_displayedHostPrompt, prompt) ? runspace : null;

    private void SyncHostPrompt(bool focusNewRequest)
    {
        var prompt = _trackedRunspace?.PendingHostPrompt;
        if (ReferenceEquals(prompt, _displayedHostPrompt))
        {
            return;
        }

        var window = TopLevel.GetTopLevel(this) as Window;
        var previousFocus = window?.FocusManager?.GetFocusedElement();
        var wasInCard = RunspaceHostPrompt.IsKeyboardFocusWithin;
        var restore = _hostPromptFocusOrigin;
        _hostPromptFocusOrigin = null;
        _displayedHostPrompt = prompt;
        RunspaceHostPrompt.ShowPrompt(prompt);
        if (prompt is not null) RevealRunspaceRequested?.Invoke();

        if (prompt is not null && focusNewRequest)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (window is { IsActive: true } && GetPromptOwner(prompt) is not null &&
                    (ReferenceEquals(window.FocusManager?.GetFocusedElement(), previousFocus) || wasInCard && window.FocusManager?.GetFocusedElement() is null))
                {
                    _hostPromptFocusOrigin = wasInCard ? restore : previousFocus as Control;
                    RunspaceHostPrompt.FocusInput();
                }
            }, DispatcherPriority.Loaded);
        }
        else if (prompt is null && wasInCard && window is { IsActive: true })
        {
            if (restore is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && TopLevel.GetTopLevel(restore) == window)
            {
                restore.Focus();
            }
            else
            {
                CommandBox.Focus();
            }
        }
    }
}
