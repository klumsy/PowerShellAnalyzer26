namespace PowerShellAnalyzer.Application.Models;

public enum WorkbenchCenterMode { Balanced, Editor, Runspace }

public sealed record WorkbenchLayout(double SidebarWidth, double InspectorWidth, double RunspaceFraction,
    bool InspectorVisible, WorkbenchCenterMode CenterMode, bool EditorSplit, double PrimaryEditorFraction)
{
    public const double MaxPreferredWidth = 8192;

    public bool IsUsable() => IsWidth(SidebarWidth) && IsWidth(InspectorWidth) &&
        IsFraction(RunspaceFraction) && IsFraction(PrimaryEditorFraction) && Enum.IsDefined(CenterMode);

    public static double NormalizeFraction(double primary, double secondary, double fallback)
    {
        var ratio = primary / (primary + secondary);
        return IsFraction(ratio) ? ratio : fallback;
    }

    private static bool IsWidth(double value) => value is >= 1 and <= MaxPreferredWidth;
    private static bool IsFraction(double value) => value is > 0 and < 1;
}
