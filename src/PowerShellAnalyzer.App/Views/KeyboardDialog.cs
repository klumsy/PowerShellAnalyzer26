using Avalonia.Controls;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

internal static class KeyboardDialog
{
    internal static Task<TResult> ShowAsync<TResult>(Window owner, Window dialog)
    {
        var result = dialog.ShowDialog<TResult>(owner);
        if (dialog.TryGetPlatformHandle() is { HandleDescriptor: "XID" })
        {
            // Retry after mapping only when the window manager left focus on our owner.
            DispatcherTimer.RunOnce(() =>
            {
                if (owner.IsVisible && owner.IsActive && dialog.IsVisible && !dialog.IsActive && owner.OwnedWindows.Contains(dialog))
                    dialog.Activate();
            }, TimeSpan.FromMilliseconds(80));
        }
        return result;
    }
}
