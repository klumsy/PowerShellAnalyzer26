using System.Text;
using Avalonia.Input;

namespace PowerShellAnalyzer.App.Editor;

internal static class SourceRichClipboard
{
    internal static readonly string HtmlFormat = OperatingSystem.IsWindows() ? "HTML Format" :
        OperatingSystem.IsMacOS() ? "public.html" : "text/html";
    internal static readonly string RtfFormat = OperatingSystem.IsWindows() ? "Rich Text Format" :
        OperatingSystem.IsMacOS() ? "public.rtf" : "text/rtf";

    internal static DataTransfer Create(string plain, string htmlFragment, string richText)
    {
        var item = new DataTransferItem();
        item.SetText(plain);
        item.Set(DataFormat.CreateBytesPlatformFormat(HtmlFormat), OperatingSystem.IsWindows()
            ? SourcePublisher.WindowsClipboardHtml(htmlFragment) : Encoding.UTF8.GetBytes(htmlFragment));
        item.Set(DataFormat.CreateBytesPlatformFormat(RtfFormat), Encoding.ASCII.GetBytes(
            OperatingSystem.IsWindows() ? richText + '\0' : richText));
        var transfer = new DataTransfer();
        transfer.Add(item);
        return transfer;
    }
}
