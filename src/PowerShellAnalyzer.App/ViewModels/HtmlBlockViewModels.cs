using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public abstract class HtmlBlockViewModel : ViewModelBase
{
}

public sealed class HtmlHeadingBlockViewModel(string text, double fontSize) : HtmlBlockViewModel
{
    public string Text { get; } = text;

    public double FontSize { get; } = fontSize;
}

public sealed class HtmlParagraphBlockViewModel(string text) : HtmlBlockViewModel
{
    public string Text { get; } = text;
}

public sealed class HtmlPreformattedBlockViewModel(string text) : HtmlBlockViewModel
{
    public string Text { get; } = text;
}

public sealed class HtmlListItemViewModel(string marker, string text) : ViewModelBase
{
    public string Marker { get; } = marker;

    public string Text { get; } = text;
}

public sealed class HtmlListBlockViewModel(IEnumerable<HtmlListItemViewModel> items) : HtmlBlockViewModel
{
    public ObservableCollection<HtmlListItemViewModel> Items { get; } = new(items);
}

public sealed class HtmlTableRowViewModel(IEnumerable<string> cells) : ViewModelBase
{
    public ObservableCollection<string> Cells { get; } = new(cells);
}

public sealed class HtmlTableBlockViewModel(IEnumerable<string> headers, IEnumerable<HtmlTableRowViewModel> rows) : HtmlBlockViewModel
{
    public ObservableCollection<string> Headers { get; } = new(headers);

    public ObservableCollection<HtmlTableRowViewModel> Rows { get; } = new(rows);
}
