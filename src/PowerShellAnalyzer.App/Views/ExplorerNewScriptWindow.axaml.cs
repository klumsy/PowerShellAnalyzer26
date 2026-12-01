using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

public partial class ExplorerNewScriptWindow : Window
{
    private readonly Func<string?, Task<string?>>? _create;
    private bool _creating;
    private bool _selectName;

    public ExplorerNewScriptWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                ScriptName.Focus();
                if (_selectName)
                {
                    ScriptName.SelectAll();
                }
            }
        }, DispatcherPriority.Input);
        ScriptName.TextChanged += (_, _) => CreateError.IsVisible = false;
        Closing += (_, e) => e.Cancel |= _creating;
    }

    internal ExplorerNewScriptWindow(string path, string name, Func<string?, Task<string?>> editName, bool duplicate = false) : this()
    {
        _create = editName;
        _selectName = true;
        Title = duplicate ? "Duplicate File" : "Rename";
        TargetFolder.Text = path;
        AutomationProperties.SetName(TargetFolder, "Current path");
        ToolTip.SetTip(TargetFolder, path);
        AutomationProperties.SetName(ScriptName, "New name");
        ScriptName.Text = name;
        ScriptName.PlaceholderText = "New name";
        NameHint.Text = duplicate ? "Copies the saved file, not unsaved edits."
            : "Enter a name in the same folder, including any file extension.";
        CreateScriptButton.Content = duplicate ? "Duplicate" : "Rename";
    }

    internal ExplorerNewScriptWindow(string folderPath, Func<string?, Task<string?>> create, bool isDirectory) : this()
    {
        _create = create;
        TargetFolder.Text = folderPath;
        ToolTip.SetTip(TargetFolder, folderPath);
        if (isDirectory)
        {
            Title = "New Folder";
            AutomationProperties.SetName(ScriptName, "Folder name");
            ScriptName.PlaceholderText = "Folder name";
            NameHint.Text = "Enter one folder name, not a path.";
        }
    }

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (_creating || _create is null)
        {
            return;
        }

        _creating = true;
        CreateError.IsVisible = false;
        SetInputEnabled(false);
        string? error;
        try
        {
            error = await _create(ScriptName.Text);
        }
        finally
        {
            _creating = false;
            SetInputEnabled(true);
        }

        if (error is null)
        {
            Close();
            return;
        }

        CreateError.Text = error;
        CreateError.IsVisible = true;
        ScriptName.Focus();
    }

    private void SetInputEnabled(bool enabled) =>
        ScriptName.IsEnabled = CreateScriptButton.IsEnabled = CancelScriptButton.IsEnabled = enabled;

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
