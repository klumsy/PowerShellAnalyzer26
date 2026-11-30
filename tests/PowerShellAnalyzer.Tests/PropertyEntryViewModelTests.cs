using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class PropertyEntryViewModelTests
{
    [Fact]
    public async Task ReentrantCommitAndEquivalentDraftsDoNotWriteTwice()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var refreshes = 0;
        var entry = new PropertyEntryViewModel("Count", "5", "Int32", true, typeof(int),
            commitValue: (value, _) =>
            {
                Assert.Equal(7, value);
                writes++;
                return pending.Task;
            },
            refreshAfterCommit: _ =>
            {
                refreshes++;
                return Task.CompletedTask;
            });
        entry.UpdateCurrentValue(5);

        Assert.True(entry.BeginEdit());
        entry.EditableText = "05";
        Assert.True(await entry.CommitEditAsync());
        Assert.Equal(0, writes);
        Assert.True(entry.BeginEdit());
        entry.EditableText = "7";
        var first = entry.CommitEditAsync();
        Assert.True(entry.IsCommitting);
        Assert.False(await entry.CommitEditAsync());
        Assert.Equal(1, writes);
        pending.SetResult();
        Assert.True(await first);
        Assert.False(await entry.CommitEditAsync());
        Assert.Equal(1, refreshes);
    }

    [Fact]
    public async Task BooleanToggleRetainsItsCapturedValueWhileReadbackIsPending()
    {
        var readback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<object?>();
        var entry = new PropertyEntryViewModel("Enabled", "False", "Boolean", true, typeof(bool),
            commitValue: (value, _) =>
            {
                writes.Add(value);
                return Task.CompletedTask;
            },
            refreshAfterCommit: _ => readback.Task);
        entry.UpdateCurrentValue(false);
        entry.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PropertyEntryViewModel.BoolValue))
            {
                settled.TrySetResult();
            }
        };

        entry.BoolValue = true;
        Assert.True(entry.IsCommitting);
        Assert.False(entry.BoolValue);
        Assert.Equal("False", entry.DisplayValue);
        entry.BoolValue = true;
        readback.SetResult();
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(entry.IsCommitting);
        Assert.False(entry.BoolValue);
        Assert.True(Assert.IsType<bool>(Assert.Single(writes)));
    }

    [Fact]
    public async Task UnknownEnumValuesAndFlagMasksAreNotSilentlyCoerced()
    {
        var writes = new List<object?>();
        Task Write(object? value, CancellationToken _)
        {
            writes.Add(value);
            return Task.CompletedTask;
        }

        var undefined = (DayOfWeek)11;
        var mode = new PropertyEntryViewModel("Mode", undefined.ToString(), "DayOfWeek", true, typeof(DayOfWeek),
            Enum.GetNames<DayOfWeek>(), Write);
        mode.UpdateCurrentValue(undefined);
        Assert.True(mode.BeginEdit());
        Assert.Contains("11", mode.EnumOptions);
        Assert.Equal("11", mode.SelectedEnumOption);
        mode.SelectedEnumOption = "Monday";
        mode.CancelEdit();
        Assert.Empty(writes);
        Assert.Equal("11", mode.DisplayValue);

        var access = new PropertyEntryViewModel("Access", "17", "FileAccess", true, typeof(FileAccess),
            Enum.GetNames<FileAccess>(), Write);
        access.UpdateCurrentValue((FileAccess)17);
        Assert.True(access.IsTextEditor);
        Assert.True(access.BeginEdit());
        access.EditableText = "2";
        Assert.False(await access.CommitEditAsync());
        Assert.Empty(writes);
        Assert.Contains("flag names", access.ErrorText, StringComparison.Ordinal);
        access.EditableText = "Read, Write";
        Assert.True(await access.CommitEditAsync());
        Assert.Equal(FileAccess.ReadWrite, Assert.Single(writes));
    }

    [Fact]
    public async Task ARejectedWriteKeepsTheDraftAndDoesNotRefresh()
    {
        var entry = new PropertyEntryViewModel("Initial", "A", "Char", true, typeof(char),
            commitValue: (_, _) => Task.FromException(new InvalidOperationException("Value rejected.")),
            refreshAfterCommit: _ => throw new InvalidOperationException("Rejected writes must not trigger readback."));
        entry.UpdateCurrentValue('A');
        Assert.True(entry.BeginEdit());
        entry.EditableText = "BC";
        Assert.False(await entry.CommitEditAsync());
        Assert.Contains("valid Char", entry.ErrorText, StringComparison.Ordinal);
        entry.EditableText = "B";
        Assert.False(await entry.CommitEditAsync());
        Assert.Equal("Initial: Value rejected.", entry.ErrorSummary);
        Assert.True(entry.IsEditing);
        Assert.Equal("B", entry.EditableText);
        Assert.Equal("A", entry.DisplayValue);
    }
}
