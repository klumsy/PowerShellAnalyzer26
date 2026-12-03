using System.Collections.Specialized;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerVisibilityTests
{
    [Fact]
    public void FiltersRetainOrderedObjectsAndKeepTheUnderlyingListing()
    {
        var dot = Row(".git", directory: true);
        var build = Row("obj", directory: true);
        var script = Row("survey.ps1");
        var metadata = Row("Thumbs.db");
        var legitimate = Row("bin");
        var nativeHidden = Row("settings.ps1");
        nativeHidden.HiddenAttribute = true;
        var listing = new ExplorerDirectoryItems { dot, build, legitimate, nativeHidden, script, metadata };
        var events = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)listing.Visible).CollectionChanged += (_, change) => events.Add(change.Action);

        listing.SetFilter(ExplorerVisibility.HideHidden | ExplorerVisibility.HideBuild);
        Assert.Equal(new[] { legitimate, script }, listing.Visible);
        Assert.Equal(new[] { dot, build, legitimate, nativeHidden, script, metadata }, listing);
        Assert.All(events, action => Assert.Equal(NotifyCollectionChangedAction.Remove, action));

        var parsed = Row("capture.ps1");
        listing.Insert(2, parsed);
        listing.Move(listing.IndexOf(script), 0);
        listing.UpdateHiddenAttribute(nativeHidden, false);
        Assert.Equal(new[] { script, parsed, legitimate, nativeHidden }, listing.Visible);
        listing.Remove(build);
        listing[listing.IndexOf(legitimate)] = FileExplorerItemViewModel.CreatePlaceholder(FileExplorerItemViewModel.LoadFailedLabel);
        Assert.Equal(new[] { script, parsed, listing[3], nativeHidden }, listing.Visible);

        listing.SetFilter(ExplorerVisibility.All);
        Assert.Equal(listing.ToArray(), listing.Visible.ToArray());
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, events);
    }

    private static FileExplorerItemViewModel Row(string name, bool directory = false) => new(name, name, directory, false);
}
