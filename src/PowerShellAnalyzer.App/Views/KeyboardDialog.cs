using Avalonia.Controls;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

internal static class KeyboardDialog
{
    internal static Task<TResult> ShowAsync<TResult>(Window owner, Window dialog)
    {
        var result = dialog.ShowDialog<TResult>(owner);
        RequestX11Focus(owner, dialog);
        return result;
    }

    internal static void Show(Window owner, Window child)
    {
        child.Show(owner);
        RequestX11Focus(owner, child);
    }

    private static void RequestX11Focus(Window owner, Window child)
    {
        if (child.TryGetPlatformHandle() is { HandleDescriptor: "XID" })
        {
            // Retry after mapping only when the window manager left focus on our owner.
            DispatcherTimer.RunOnce(() =>
            {
                if (owner.IsVisible && owner.IsActive && child.IsVisible && !child.IsActive && owner.OwnedWindows.Contains(child))
                    child.Activate();
            }, TimeSpan.FromMilliseconds(80));
        }
    }
}
