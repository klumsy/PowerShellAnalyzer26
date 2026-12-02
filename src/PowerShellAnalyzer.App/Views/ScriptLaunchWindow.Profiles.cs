using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ScriptLaunchWindow
{
    private static readonly StringComparer ProfileNames = StringComparer.OrdinalIgnoreCase;
    private MainWindowViewModel.ScriptLaunchProfileAccess? _profileAccess;
    private CancellationTokenSource? _profileLifetime;
    private ScriptLaunchProfileSet? _savedProfiles;
    private string? _editingProfile;
    private string? _pendingDelete;

    private void ConfigureProfiles(MainWindowViewModel.ScriptLaunchProfileAccess? profiles)
    {
        if (profiles is null)
        {
            Height = 385;
            return;
        }

        _profileAccess = profiles;
        _profileLifetime = new();
        LaunchProfilesPanel.IsVisible = true;
        Opened += OnProfilesOpened;
        Closed += (_, _) =>
        {
            _profileLifetime?.Cancel();
            _profileLifetime?.Dispose();
            _profileLifetime = null;
        };
    }

    private async void OnProfilesOpened(object? sender, EventArgs e)
    {
        if (_profileAccess is not { } access || _profileLifetime is not { } lifetime) return;
        var token = lifetime.Token;
        LaunchProfileStatus.Text = "Reading saved profiles...";
        try
        {
            var set = await access.Load(token);
            if (!CanPresent(token)) return;
            SetProfiles(set, null);
            LaunchProfileStatus.Text = set.Profiles.Count == 0
                ? "Name and save these settings to use them again."
                : "Load a profile to review its settings before running or debugging.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsProfileError(error))
        {
            if (CanPresent(token)) LaunchProfileStatus.Text = $"Could not read profiles. {error.Message}";
        }
    }

    private void OnLoadProfileClick(object? sender, RoutedEventArgs e)
    {
        if (_checking || SelectedProfile() is not { } profile) return;
        CancelDelete();
        _editingProfile = profile.Name;
        LaunchProfileName.Text = profile.Name;
        ApplyOptions(profile.Options);
        UpdateProfileActions();
        LaunchProfileStatus.Text = $"Loaded {profile.Name}. Review the settings, then " +
            (_configureOnly ? "choose Use Settings." : "choose Run or Debug.");
    }

    private async void OnSaveProfileClick(object? sender, RoutedEventArgs e) => await SaveProfileAsync();

    private async void OnProfileNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        await SaveProfileAsync();
    }

    private async Task SaveProfileAsync()
    {
        if (_checking || _savedProfiles is not { } set) return;
        CancelDelete();
        var name = LaunchProfileName.Text?.Trim();
        if (!ScriptLaunchProfile.IsValidName(name))
        {
            LaunchProfileStatus.Text = "Enter a profile name (up to 64 characters).";
            LaunchProfileName.Focus();
            return;
        }
        if (!ScriptLaunchOptions.TryParse(LaunchDirectory.Text, LaunchNamed.Text, LaunchPositional.Text,
                out var options, out var error))
        {
            LaunchProfileStatus.Text = error;
            return;
        }

        var existing = set.Profiles.FirstOrDefault(profile => ProfileNames.Equals(name, profile.Name));
        if (existing is not null && !ProfileNames.Equals(_editingProfile, existing.Name))
        {
            LaunchProfileStatus.Text = "That name is already saved. Load it before updating, or choose a different name.";
            return;
        }

        var renamedOrUpdated = existing?.Name ?? name!;
        var edited = set with
        {
            Profiles = [.. set.Profiles.Where(profile => !ReferenceEquals(existing, profile)), new(renamedOrUpdated, options)]
        };
        if (await WriteProfilesAsync(edited, renamedOrUpdated) is null) return;
        _editingProfile = renamedOrUpdated;
        LaunchProfileName.Text = renamedOrUpdated;
        UpdateProfileActions();
        LaunchProfileStatus.Text = $"Saved {renamedOrUpdated}. Nothing was run.";
    }

    private async void OnDeleteProfileClick(object? sender, RoutedEventArgs e)
    {
        if (_checking || _savedProfiles is not { } set || SelectedProfile() is not { } selected) return;
        if (!ProfileNames.Equals(_pendingDelete, selected.Name))
        {
            _pendingDelete = selected.Name;
            DeleteLaunchProfileButton.Content = "Confirm delete";
            LaunchProfileStatus.Text = $"Delete {selected.Name}? Select Confirm delete to remove the saved profile.";
            return;
        }

        var edited = set with { Profiles = [.. set.Profiles.Where(profile => !ReferenceEquals(selected, profile))] };
        CancelDelete();
        if (await WriteProfilesAsync(edited, null) is null) return;
        if (ProfileNames.Equals(_editingProfile, selected.Name))
        {
            _editingProfile = null;
            LaunchProfileName.Text = null;
        }
        UpdateProfileActions();
        LaunchProfileStatus.Text = $"Deleted {selected.Name}. The launch settings in this dialog were not changed.";
    }

    private async Task<ScriptLaunchProfileSet?> WriteProfilesAsync(ScriptLaunchProfileSet edited, string? select)
    {
        if (_profileAccess is not { } access || _profileLifetime is not { } lifetime) return null;
        var token = lifetime.Token;
        SetChecking(true);
        try
        {
            var updated = await access.Save(edited, token);
            if (!CanPresent(token)) return null;
            SetProfiles(updated, select);
            return updated;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception error) when (IsProfileError(error))
        {
            if (CanPresent(token)) LaunchProfileStatus.Text = $"Could not change saved profiles. {error.Message}";
            return null;
        }
        finally
        {
            if (CanPresent(token)) SetChecking(false);
        }
    }

    private void OnProfileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        CancelDelete();
        UpdateProfileActions();
    }

    private void OnProfileNameChanged(object? sender, TextChangedEventArgs e)
    {
        CancelDelete();
        UpdateProfileActions();
    }

    private void SetProfiles(ScriptLaunchProfileSet set, string? select)
    {
        _savedProfiles = set;
        LaunchProfilesList.ItemsSource = set.Profiles.Select(profile => profile.Name).ToArray();
        LaunchProfilesList.SelectedItem = select;
        UpdateProfileActions();
    }

    private void UpdateProfileActions()
    {
        if (SaveLaunchProfileButton is null) return; // Input events can fire during XAML initialization.
        var name = LaunchProfileName.Text?.Trim();
        SaveLaunchProfileButton.IsEnabled = _savedProfiles is not null && !string.IsNullOrEmpty(name);
        SaveLaunchProfileButton.Content = name is not null && ProfileNames.Equals(name, _editingProfile)
            ? "Update profile" : "Save profile";
        LoadLaunchProfileButton.IsEnabled = DeleteLaunchProfileButton.IsEnabled = SelectedProfile() is not null;
    }

    private void CancelDelete()
    {
        if (_pendingDelete is null) return;
        _pendingDelete = null;
        DeleteLaunchProfileButton.Content = "Delete";
    }

    private ScriptLaunchProfile? SelectedProfile() => LaunchProfilesList.SelectedItem is string name
        ? _savedProfiles?.Profiles.FirstOrDefault(profile => ProfileNames.Equals(profile.Name, name)) : null;

    private bool CanPresent(CancellationToken token) => !token.IsCancellationRequested && IsVisible;

    private static bool IsProfileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException;
}
