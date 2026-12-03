using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WatchPickerLifecycleUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WatchPickerDoesNotPublishLateResultsAfterDraftOrScopeChanges(bool changeDraft)
    {
        var input = new TextBox { Text = "$reading" };
        var picker = new WatchCompletionPicker();
        var window = new Window { Width = 400, Height = 320, Content = new StackPanel { Children = { input, picker } } };
        var result = new TaskCompletionSource<IReadOnlyList<CompletionItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scopeIsCurrent = true;
        CancellationToken request = default;
        picker.Configure(input, () => new(() => scopeIsCurrent, (_, _, token) =>
        {
            request = token;
            return result.Task;
        }));

        window.Show();
        try
        {
            Assert.True(input.Focus());
            input.CaretIndex = input.Text!.Length;
            var key = new KeyEventArgs { Key = Key.Space, KeyModifiers = KeyModifiers.Control };
            var opening = picker.HandleKeyAsync(key);
            Assert.True(key.Handled && request.CanBeCanceled);
            var enter = new KeyEventArgs { Key = Key.Enter };
            Assert.True(await picker.HandleKeyAsync(enter));
            Assert.True(enter.Handled);

            if (changeDraft)
            {
                input.CaretIndex--;
                Assert.True(request.IsCancellationRequested);
            }
            else scopeIsCurrent = false;

            result.SetResult([new("$readingName", "readingName", "Stored frame variable", 0, 8, CompletionKind.Variable)]);
            Assert.True(await opening);
            Assert.False(picker.FindControl<Popup>("WatchSuggestions")!.IsOpen);
            Assert.Equal("$reading", input.Text);
        }
        finally { window.Close(); }
    }
}
